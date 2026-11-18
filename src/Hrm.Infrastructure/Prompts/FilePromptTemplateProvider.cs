using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Features.Prompts;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Prompts;

/// <summary>Immutable startup snapshot, never reads from an agent worktree or reloads mid-run.</summary>
public sealed class FilePromptTemplateProvider : IPromptTemplateProvider
{
    private static readonly Regex FileName = new(
        @"\A([a-z][a-z0-9-]{0,63})\.v([1-9][0-9]*)\.md\z",
        RegexOptions.NonBacktracking
    );
    private readonly IReadOnlyDictionary<(string Id, int Version), PromptTemplate> _templates;
    private readonly IReadOnlyDictionary<string, int> _active;

    public FilePromptTemplateProvider(IOptions<PromptOptions> options)
    {
        var settings = options.Value;
        var root = System.IO.Path.GetFullPath(settings.Path, AppContext.BaseDirectory);
        if (!Directory.Exists(root))
            throw new InvalidOperationException($"Prompt directory does not exist: {root}");
        RejectLink(new DirectoryInfo(root));
        var templates = new Dictionary<(string, int), PromptTemplate>();
        foreach (
            var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal)
        )
        {
            RejectLink(new DirectoryInfo(directory));
            var role = System.IO.Path.GetFileName(directory);
            if (!PromptCatalog.DefaultNames.ContainsKey(role))
                throw new InvalidOperationException($"Unknown prompt role directory: {directory}");
            if (Directory.EnumerateDirectories(directory).Any())
                throw new InvalidOperationException(
                    $"Nested prompt directories are not supported: {directory}"
                );
            foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
            {
                RejectLink(new FileInfo(file));
                var match = FileName.Match(System.IO.Path.GetFileName(file));
                if (!match.Success || !int.TryParse(match.Groups[2].Value, out var version))
                    throw new InvalidOperationException(
                        $"Invalid prompt filename: {file}; expected name.v<N>.md."
                    );
                if (new FileInfo(file).Length > 1048576)
                    throw new InvalidOperationException($"Prompt file is too large: {file}");
                try
                {
                    var template = new PromptTemplate(
                        role + "/" + match.Groups[1].Value,
                        version,
                        File.ReadAllText(file)
                    );
                    PromptCatalog.Validate(template);
                    templates.Add((template.Id, version), template);
                }
                catch (ArgumentException ex)
                {
                    throw new InvalidOperationException(
                        $"Invalid prompt file {file}: {ex.Message}",
                        ex
                    );
                }
            }
        }
        _templates = templates.ToFrozenDictionary();
        _active = settings.Active.ToFrozenDictionary(StringComparer.Ordinal);
        foreach (var role in settings.Active.Keys.Concat(settings.Profiles.Keys))
            if (!PromptCatalog.DefaultNames.ContainsKey(role) || role == "context")
                throw new InvalidOperationException(
                    $"Unknown or non-configurable prompt role: {role}"
                );
        foreach (var (role, name) in PromptCatalog.DefaultNames)
        {
            var profile = settings.Profiles.GetValueOrDefault(role);
            if (
                profile?.TimeoutSeconds is < 1
                || (profile?.Model is not null && string.IsNullOrWhiteSpace(profile.Model))
                || profile?.AllowedTools is { Count: 0 }
                || profile?.AllowedTools?.Any(string.IsNullOrWhiteSpace) == true
            )
                throw new InvalidOperationException($"Invalid agent profile: {role}");
            if (
                role is "planner" or "context"
                && (
                    profile?.Model is not null
                    || profile?.AllowedTools is not null
                    || profile?.TimeoutSeconds is not null
                )
            )
                throw new InvalidOperationException(
                    $"{role} does not use the CLI execution controls; configure its provider separately."
                );
            _ = Get(role, profile?.Template ?? name, role == "context" ? 1 : null);
        }
    }

    public PromptTemplate Get(string role, string name, int? version = null)
    {
        var id = role + "/" + name;
        var selected =
            version
            ?? (
                _active.TryGetValue(role, out var pinned)
                    ? pinned
                    : _templates
                        .Keys.Where(k => k.Id == id)
                        .Select(k => k.Version)
                        .DefaultIfEmpty(0)
                        .Max()
            );
        return _templates.TryGetValue((id, selected), out var template)
            ? template
            : throw new InvalidOperationException($"Prompt template not found: {id}.v{selected}.");
    }

    private static void RejectLink(FileSystemInfo info)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(
                $"Prompt symlinks are not supported: {info.FullName}"
            );
    }
}
