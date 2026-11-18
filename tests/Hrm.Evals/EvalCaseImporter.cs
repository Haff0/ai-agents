using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Evals;

public sealed record ImportedCase(string Id, string Directory, string SourceId);

public sealed record ImportRejection(int Line, string? SourceId, string Reason);

public sealed record ImportResult(
    IReadOnlyList<ImportedCase> Imported,
    IReadOnlyList<ImportRejection> Rejected,
    bool LimitReached
);

/// <summary>
/// Offline importer for HumanEval-style JSONL (task_id, prompt, canonical_solution, test,
/// entry_point). It never touches the network. The label <c>expectedTier</c> is an assumption
/// derived from solution size, not a measured label.
/// </summary>
public static class EvalCaseImporter
{
    public const int DefaultMaxCases = 20;
    public const string SolutionPath = "src/solution.py";

    /// <summary>Every imported case id starts with this; reports use it to keep the group apart.</summary>
    public const string IdPrefix = "imported-";

    public static bool IsImportedId(string caseId) =>
        caseId.StartsWith(IdPrefix, StringComparison.Ordinal);

    private const int MaxLineChars = 256 * 1024;
    private const int MaxMaxCases = 1000;

    private static readonly Regex SourcePattern = new(
        "^[a-z0-9][a-z0-9-]{1,31}$",
        RegexOptions.CultureInvariant
    );
    private static readonly Regex EntryPointPattern = new(
        "^[A-Za-z_][A-Za-z0-9_]{0,63}$",
        RegexOptions.CultureInvariant
    );
    private static readonly Regex NonSlugPattern = new("[^a-z0-9]+", RegexOptions.CultureInvariant);

    public static async Task<ImportResult> ImportAsync(
        string inputFile,
        string source,
        string outputRoot,
        int maxCases,
        CancellationToken ct
    )
    {
        if (!SourcePattern.IsMatch(source))
            throw new ArgumentException("Unsafe source name.", nameof(source));
        if (maxCases < 1 || maxCases > MaxMaxCases)
            throw new ArgumentOutOfRangeException(nameof(maxCases));

        var sourceRoot = Path.GetFullPath(Path.Combine(outputRoot, source));
        Directory.CreateDirectory(sourceRoot);

        var imported = new List<ImportedCase>();
        var rejected = new List<ImportRejection>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var limitReached = false;
        var lineNumber = 0;
        await foreach (var line in File.ReadLinesAsync(inputFile, ct))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
                continue;
            if (imported.Count >= maxCases)
            {
                limitReached = true;
                break;
            }
            if (line.Length > MaxLineChars)
            {
                rejected.Add(new(lineNumber, null, "Line exceeds the size limit."));
                continue;
            }

            var parsed = TryParse(line, out var record, out var reason);
            if (!parsed || record is null)
            {
                rejected.Add(new(lineNumber, record?.TaskId, reason));
                continue;
            }

            var mapped = MapToCase(record, source);
            if (mapped.Error is not null)
            {
                rejected.Add(new(lineNumber, record.TaskId, mapped.Error));
                continue;
            }
            if (!seen.Add(mapped.Id))
            {
                rejected.Add(new(lineNumber, record.TaskId, "Duplicate id in the input file."));
                continue;
            }

            var directory = Path.GetFullPath(Path.Combine(sourceRoot, mapped.Id));
            if (
                !directory.StartsWith(
                    sourceRoot + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal
                )
            )
            {
                rejected.Add(new(lineNumber, record.TaskId, "Case path escapes the output root."));
                continue;
            }
            if (Directory.Exists(directory) || File.Exists(directory))
            {
                rejected.Add(new(lineNumber, record.TaskId, "Case directory already exists."));
                continue;
            }

            var failure = WriteAndVerify(directory, mapped.Files);
            if (failure is not null)
            {
                rejected.Add(new(lineNumber, record.TaskId, failure));
                continue;
            }
            imported.Add(new(mapped.Id, directory, record.TaskId));
        }
        return new ImportResult(imported, rejected, limitReached);
    }

    internal sealed record HumanEvalRecord(
        string TaskId,
        string Prompt,
        string CanonicalSolution,
        string Test,
        string EntryPoint
    );

    internal sealed record MappedCase(
        string Id,
        IReadOnlyDictionary<string, string> Files,
        string? Error
    );

    private static bool TryParse(string line, out HumanEvalRecord? record, out string reason)
    {
        record = null;
        reason = "";
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            reason = "Line is not valid JSON.";
            return false;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                reason = "Line is not a JSON object.";
                return false;
            }
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (
                var name in new[]
                {
                    "task_id",
                    "prompt",
                    "canonical_solution",
                    "test",
                    "entry_point",
                }
            )
            {
                if (
                    !root.TryGetProperty(name, out var value)
                    || value.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(value.GetString())
                )
                {
                    reason = $"Missing or empty required field '{name}'.";
                    if (values.TryGetValue("task_id", out var id))
                        record = new(id, "", "", "", "");
                    return false;
                }
                values[name] = value.GetString()!;
            }
            record = new(
                values["task_id"],
                Normalize(values["prompt"]),
                Normalize(values["canonical_solution"]),
                Normalize(values["test"]),
                values["entry_point"]
            );
            return true;
        }
    }

    internal static MappedCase MapToCase(HumanEvalRecord record, string source)
    {
        var error = ValidateRecord(record);
        if (error is not null)
            return new("", new Dictionary<string, string>(), error);

        var id = BuildId(source, record.TaskId);
        if (id is null)
            return new("", new Dictionary<string, string>(), "Cannot derive a safe case id.");

        var stub = record.Prompt.TrimEnd('\n') + "\n    raise NotImplementedError\n";
        var reference =
            record.Prompt.TrimEnd('\n') + "\n" + record.CanonicalSolution.TrimEnd('\n') + "\n";
        var tier = AssumeTier(record.CanonicalSolution);
        var metadata = new Dictionary<string, object>
        {
            ["schemaVersion"] = 1,
            ["id"] = id,
            ["title"] = $"{record.TaskId}: {record.EntryPoint}",
            ["prompt"] =
                $"Implement the Python function `{record.EntryPoint}` in `{SolutionPath}`. "
                + "Keep the signature and docstring; the body currently raises NotImplementedError. "
                + "Replace it so the function satisfies the docstring.\n\n"
                + record.Prompt,
            ["difficulty"] = "medium",
            ["expectedTier"] = tier.ToString(),
            ["filesScope"] = new[] { SolutionPath },
            ["expectedFiles"] = new Dictionary<string, string> { [SolutionPath] = reference },
            ["expectationMode"] = "behavior",
            ["checkTimeoutSeconds"] = 60,
            ["imported"] = new Dictionary<string, object>
            {
                ["source"] = source,
                ["sourceId"] = record.TaskId,
                ["expectedTierIsAssumption"] = true,
            },
        };
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["case.yaml"] =
                JsonSerializer.Serialize(
                    metadata,
                    new JsonSerializerOptions { WriteIndented = true }
                ) + "\n",
            ["repo/" + SolutionPath] = stub,
            ["reference/" + SolutionPath] = reference,
            ["check.sh"] =
                "#!/usr/bin/env bash\nset -euo pipefail\n"
                + "python3 -B -c \"import ast,pathlib; [ast.parse(p.read_text(encoding='utf-8')) for p in pathlib.Path('src').glob('*.py')]\"\n",
            ["expect.sh"] =
                "#!/usr/bin/env bash\nset -euo pipefail\n"
                + "case_dir=\"$(cd \"$(dirname \"$0\")\" && pwd)\"\n"
                + "PYTHONPATH=\"$PWD/src\" python3 -B \"$case_dir/checks/run_check.py\"\n",
            ["checks/run_check.py"] =
                record.Test.TrimEnd('\n')
                + $"\n\nfrom solution import {record.EntryPoint}\n\ncheck({record.EntryPoint})\n",
        };
        return new(id, files, null);
    }

    private static string? ValidateRecord(HumanEvalRecord record)
    {
        var taskId = record.TaskId;
        if (
            taskId.Length > 200
            || taskId.Contains("..", StringComparison.Ordinal)
            || taskId.Contains('\\')
            || taskId.Contains(':')
            || taskId.StartsWith('/')
            || taskId.Any(char.IsControl)
        )
            return "Unsafe task_id.";
        if (!EntryPointPattern.IsMatch(record.EntryPoint))
            return "Invalid entry_point.";
        if (
            !Regex.IsMatch(
                record.Prompt,
                $@"(?m)^def\s+{Regex.Escape(record.EntryPoint)}\s*\(",
                RegexOptions.CultureInvariant
            )
        )
            return "prompt does not define entry_point.";
        if (!Regex.IsMatch(record.Test, @"(?m)^def\s+check\s*\(", RegexOptions.CultureInvariant))
            return "test does not define check().";
        if (
            record.Prompt.Contains('\0')
            || record.CanonicalSolution.Contains('\0')
            || record.Test.Contains('\0')
        )
            return "Fields contain NUL characters.";
        return null;
    }

    internal static string? BuildId(string source, string taskId)
    {
        var slug = NonSlugPattern.Replace(taskId.ToLowerInvariant(), "-").Trim('-');
        if (slug.StartsWith(source + "-", StringComparison.Ordinal))
            slug = slug[(source.Length + 1)..];
        if (slug.Length == 0)
            return null;
        var id = $"{IdPrefix}{source}-{slug}";
        if (id.Length > 64)
        {
            var hash = Convert
                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(taskId)))[..8]
                .ToLowerInvariant();
            id = id[..55].TrimEnd('-') + "-" + hash;
        }
        return id;
    }

    // Assumption, not a label: sized by the reference solution only.
    internal static ModelTier AssumeTier(string canonicalSolution)
    {
        var lines = canonicalSolution.Split('\n').Count(l => !string.IsNullOrWhiteSpace(l));
        return lines <= 5 ? ModelTier.T1
            : lines <= 12 ? ModelTier.T2
            : ModelTier.T3;
    }

    private static string? WriteAndVerify(
        string directory,
        IReadOnlyDictionary<string, string> files
    )
    {
        try
        {
            foreach (var (relative, content) in files)
            {
                if (!EvalCaseLoader.SafeRelativePath(relative))
                    throw new InvalidOperationException("Unsafe generated path.");
                var path = Path.GetFullPath(
                    Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar))
                );
                if (
                    !path.StartsWith(
                        directory + Path.DirectorySeparatorChar,
                        StringComparison.Ordinal
                    )
                )
                    throw new InvalidOperationException("Generated path escapes the case.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content, new UTF8Encoding(false));
            }
            EvalCaseLoader.Load(directory);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryDelete(directory);
            return $"Rejected by EvalCaseLoader: {ex.GetType().Name}";
        }
    }

    internal static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Normalize(string value) =>
        value.Replace("\r\n", "\n").Replace("\r", "\n");
}
