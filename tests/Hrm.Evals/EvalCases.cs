using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Routing;
using Hrm.Infrastructure.Validation;

namespace Hrm.Evals;

public sealed record EvalCase(
    string Id,
    string Title,
    string Prompt,
    string Difficulty,
    ModelTier ExpectedTier,
    IReadOnlyList<string> FilesScope,
    IReadOnlyDictionary<string, string> ExpectedFiles,
    string DirectoryPath
)
{
    public string ExpectationMode { get; init; } = "exact";
    public int CheckTimeoutSeconds { get; init; } = 10;
    public string ExpectationScript => Path.Combine(DirectoryPath, "expect.sh");
    public string RepositoryPath => Path.Combine(DirectoryPath, "repo");
    public string ReferencePath => Path.Combine(DirectoryPath, "reference");
    public string CheckScript => Path.Combine(DirectoryPath, "check.sh");
}

public static class EvalCaseLoader
{
    private static readonly Regex IdPattern = new(
        "^[a-z0-9][a-z0-9-]{2,63}$",
        RegexOptions.CultureInvariant
    );

    // JSON is valid YAML 1.2. Strict schema avoids external parsers and unsafe YAML tags.
    public static EvalCase Load(string directory)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "case.yaml")));
        var root = doc.RootElement;
        if (
            root.ValueKind != JsonValueKind.Object
            || root.GetProperty("schemaVersion").GetInt32() != 1
        )
            throw new FormatException("Unsupported eval schemaVersion.");
        if (
            root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count()
            != root.EnumerateObject().Count()
        )
            throw new FormatException("Duplicate eval metadata fields.");

        var mode = root.TryGetProperty("expectationMode", out var m) ? m.GetString() : "exact";
        var timeout = root.TryGetProperty("checkTimeoutSeconds", out var t) ? t.GetInt32() : 10;
        if (
            mode is not ("exact" or "behavior")
            || timeout < 1
            || timeout > 300
            || (mode == "behavior" && !File.Exists(Path.Combine(directory, "expect.sh")))
        )
            throw new FormatException("Invalid expectation mode, script or check timeout.");

        var id = root.GetProperty("id").GetString() ?? "";
        var title = root.GetProperty("title").GetString() ?? "";
        var prompt = root.GetProperty("prompt").GetString() ?? "";
        var difficulty = root.GetProperty("difficulty").GetString() ?? "";
        var tierText = root.GetProperty("expectedTier").GetString();
        if (
            !IdPattern.IsMatch(id)
            || !string.Equals(
                Path.GetFileName(Path.GetFullPath(directory)),
                id,
                StringComparison.Ordinal
            )
        )
            throw new FormatException("Case id must be a safe directory name.");
        if (
            string.IsNullOrWhiteSpace(title)
            || string.IsNullOrWhiteSpace(prompt)
            || string.IsNullOrWhiteSpace(difficulty)
            || !Enum.TryParse<ModelTier>(tierText, ignoreCase: false, out var tier)
            || !Enum.IsDefined(tier)
        )
            throw new FormatException($"Invalid metadata for eval '{id}'.");

        var scope = root.GetProperty("filesScope")
            .EnumerateArray()
            .Select(x => x.GetString() ?? "")
            .ToArray();
        if (scope.Length == 0 || scope.Any(p => !SafeRelativePath(p)))
            throw new FormatException($"Unsafe/empty filesScope for eval '{id}'.");

        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in root.GetProperty("expectedFiles").EnumerateObject())
        {
            if (!SafeRelativePath(item.Name) || !GlobMatcher.IsMatchAny(scope, item.Name))
                throw new FormatException(
                    $"Expected path '{item.Name}' is unsafe or outside scope."
                );
            expected.Add(
                item.Name,
                item.Value.GetString()
                    ?? throw new FormatException("Expected content must be text.")
            );
        }
        if (
            expected.Count == 0
            || !Directory.Exists(Path.Combine(directory, "repo"))
            || !Directory.Exists(Path.Combine(directory, "reference"))
            || !File.Exists(Path.Combine(directory, "check.sh"))
        )
            throw new FormatException(
                $"Eval '{id}' needs repo/, reference/, check.sh and expectedFiles."
            );

        foreach (var (path, contents) in expected)
        {
            var reference = Path.Combine(
                directory,
                "reference",
                path.Replace('/', Path.DirectorySeparatorChar)
            );
            if (!File.Exists(reference))
                throw new FormatException($"Reference mismatch for '{path}'.");

            var actual = NormalizeLineEndings(File.ReadAllText(reference));
            if (actual != NormalizeLineEndings(contents))
                throw new FormatException($"Reference mismatch for '{path}'.");
        }
        return new EvalCase(
            id,
            title,
            prompt,
            difficulty,
            tier,
            scope,
            expected,
            Path.GetFullPath(directory)
        )
        {
            ExpectationMode = mode,
            CheckTimeoutSeconds = timeout,
        };
    }

    private static string NormalizeLineEndings(string value) =>
        value.Replace("\r\n", "\n").Replace("\r", "\n");

    public static IReadOnlyList<EvalCase> LoadAll(string root)
    {
        var cases = Directory
            .GetDirectories(root)
            .Where(d => File.Exists(Path.Combine(d, "case.yaml")))
            .OrderBy(d => d, StringComparer.Ordinal)
            .Select(Load)
            .ToArray();
        if (cases.Length == 0)
            throw new FormatException("Eval suite contains no cases.");
        return cases;
    }

    public static bool SafeRelativePath(string path) =>
        !string.IsNullOrWhiteSpace(path)
        && !Path.IsPathRooted(path)
        && !path.StartsWith('/')
        && !path.Contains('\\')
        && !path.Contains(':')
        && !path.Contains('\0')
        && path.Split('/').All(part => part.Length > 0 && part != "." && part != "..")
        && !path.Equals(".git", StringComparison.OrdinalIgnoreCase)
        && !path.Equals(".ai-run", StringComparison.OrdinalIgnoreCase)
        && !path.StartsWith(".git/", StringComparison.OrdinalIgnoreCase)
        && !path.StartsWith(".ai-run/", StringComparison.OrdinalIgnoreCase);
}
