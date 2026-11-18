using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Security;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Memory;

/// <summary>Reads only regular root blobs from the requested commit; never follows worktree symlinks.</summary>
public sealed class GitRepoConventionsProvider(
    IOptions<ProjectMemoryOptions> options,
    IOutputRedactor redactor,
    ISecretScanner scanner
) : IRepoConventionsProvider
{
    private readonly ConcurrentDictionary<
        string,
        (DateTime Expires, IReadOnlyList<RepoConvention> Items)
    > _cache = new();
    private readonly object _cacheGate = new();
    private static readonly Regex CommitId = new(
        "\\A[0-9a-fA-F]{40}(?:[0-9a-fA-F]{24})?\\z",
        RegexOptions.CultureInvariant
    );
    private const int MaxFileChars = 32768;

    public async Task<IReadOnlyList<RepoConvention>> ReadAsync(
        RepoConventionsRequest request,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        var o = options.Value;
        o.Validate();
        if (
            !o.Enabled
            || !CommitId.IsMatch(request.Commit)
            || request.TenantId == Guid.Empty
            || request.ProjectId == Guid.Empty
        )
            return Array.Empty<RepoConvention>();
        var material =
            $"{request.TenantId:N}/{request.ProjectId:N}/{request.RepoIdentity}/{request.Commit}";
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        if (_cache.TryGetValue(key, out var cached) && cached.Expires > DateTime.UtcNow)
            return cached.Items;
        var items = new List<RepoConvention>();
        foreach (var path in new[] { "AGENTS.md", "CLAUDE.md", "README.md" })
        {
            var tree = await GitRunner.RunAsync(
                "git",
                request.WorkspacePath,
                new[] { "ls-tree", request.Commit, "--", path },
                ct,
                5,
                maxOutputChars: 1024
            );
            if (!tree.Ok || tree.OutputTruncated)
                continue;
            var fields = tree
                .StdOut.Trim()
                .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (
                fields.Length != 4
                || fields[0] is not ("100644" or "100755")
                || fields[1] != "blob"
                || !CommitId.IsMatch(fields[2])
            )
                continue;
            var blob = await GitRunner.RunAsync(
                "git",
                request.WorkspacePath,
                new[] { "cat-file", "blob", fields[2] },
                ct,
                5,
                maxOutputChars: MaxFileChars
            );
            if (!blob.Ok || blob.OutputTruncated)
                continue;
            var text = path == "README.md" ? BuildSections(blob.StdOut) : blob.StdOut;
            if (string.IsNullOrWhiteSpace(text))
                continue;
            // Secrets are excluded entirely before any cached context is retained.
            if (scanner.ScanText(text, path).Count != 0)
                continue;
            text = redactor.Redact(text);
            items.Add(new(path, request.Commit, text));
        }
        var result = items.ToArray();
        lock (_cacheGate)
        {
            if (_cache.Count >= o.CacheEntries)
                _cache.Clear();
            _cache[key] = (DateTime.UtcNow.AddMinutes(o.CacheMinutes), result);
        }
        return result;
    }

    private static string BuildSections(string readme)
    {
        var output = new StringBuilder();
        int activeLevel = 0;
        bool fenced = false;
        foreach (var line in readme.Split('\n'))
        {
            if (
                line.TrimStart().StartsWith("```", StringComparison.Ordinal)
                || line.TrimStart().StartsWith("~~~", StringComparison.Ordinal)
            )
                fenced = !fenced;
            var level = !fenced ? line.TakeWhile(c => c == '#').Count() : 0;
            if (level > 0 && line.Length > level && line[level] == ' ')
            {
                if (activeLevel > 0 && level <= activeLevel)
                    activeLevel = 0;
                var title = line[level..].ToLowerInvariant();
                if (
                    activeLevel == 0
                    && new[] { "build", "test", "kiểm thử", "biên dịch" }.Any(title.Contains)
                )
                    activeLevel = level;
            }
            if (activeLevel > 0)
                output.AppendLine(line);
        }
        return output.ToString();
    }
}
