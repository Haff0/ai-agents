using System.Globalization;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Features.WorkRequests.Execution;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Hrm.Infrastructure.Guardrails;

public sealed class ChangePolicyEvaluator : IChangePolicyEvaluator
{
    public static readonly string[] DefaultProtectedPaths =
    {
        ".github/**",
        "**/Dockerfile*",
        "**/docker-compose*",
        "**/compose*.yml",
        "**/*.csproj",
        "**/*.fsproj",
        "**/Directory.*.props",
        "**/Directory.*.targets",
        "**/NuGet.Config",
        "**/packages.lock.json",
        "**/package.json",
        "**/package-lock.json",
        "**/yarn.lock",
        "**/pnpm-lock.yaml",
        "**/requirements*.txt",
        "**/pyproject.toml",
        "**/poetry.lock",
        "**/Cargo.toml",
        "**/Cargo.lock",
        "scripts/**",
        ".githooks/**",
        ".husky/**",
        ".gitmodules",
        ".gitattributes",
    };

    /// <summary>Quyết định nặng nhất đã gặp và danh sách vi phạm (tối đa 100, đường dẫn đã che secret và làm phẳng).</summary>
    private sealed class Findings
    {
        public PolicyDecision Decision { get; private set; } = PolicyDecision.Allowed;
        public List<PolicyViolation> Violations { get; } = new();

        public void Add(string rule, string path, string detail, PolicyDecision kind)
        {
            Decision = (PolicyDecision)Math.Max((int)Decision, (int)kind);
            var safe = SecretRedactor.Redact(path).Replace('\r', ' ').Replace('\n', ' ');
            if (Violations.Count < 100)
                Violations.Add(new(rule, safe[..Math.Min(400, safe.Length)], detail));
        }
    }

    /// <summary>Giới hạn hiệu lực: giá trị nhỏ hơn giữa chính sách hệ thống và của project.</summary>
    private readonly record struct Limits(int MaxFiles, int MaxLines, int MaxFileKb, int MaxDiffKb);

    /// <summary>Chính sách, phạm vi và project áp dụng cho từng file.</summary>
    private sealed record Rules(
        ChangePolicy Policy,
        IReadOnlyList<string> FilesScope,
        ProjectChangePolicy? Project,
        Limits Limits
    );

    public PolicyVerdict Evaluate(
        ChangeSet changes,
        ChangePolicy policy,
        IReadOnlyList<string> filesScope,
        ProjectChangePolicy? project = null
    )
    {
        Validate(policy);
        var findings = new Findings();
        var limits = new Limits(
            Math.Min(policy.MaxFilesChanged, project?.MaxFilesChanged ?? policy.MaxFilesChanged),
            Math.Min(policy.MaxLinesChanged, project?.MaxLinesChanged ?? policy.MaxLinesChanged),
            Math.Min(policy.MaxFileSizeKb, project?.MaxFileSizeKb ?? policy.MaxFileSizeKb),
            Math.Min(policy.MaxDiffSizeKb, project?.MaxDiffSizeKb ?? policy.MaxDiffSizeKb)
        );
        CheckTotals(changes, limits, findings);
        var rules = new Rules(policy, filesScope, project, limits);
        foreach (var file in changes.Files)
            CheckFile(file, rules, findings);
        return new(findings.Decision, findings.Violations);
    }

    private static void CheckTotals(ChangeSet changes, Limits limits, Findings findings)
    {
        if (changes.Files.Count > limits.MaxFiles)
            findings.Add(
                "MaxFilesChanged",
                "",
                "Changed-file count exceeds policy.",
                PolicyDecision.Denied
            );
        if (changes.Files.Sum(f => f.AddedLines + f.DeletedLines) > limits.MaxLines)
            findings.Add(
                "MaxLinesChanged",
                "",
                "Changed-line count exceeds policy.",
                PolicyDecision.Denied
            );
        if (changes.DiffBytes > (long)limits.MaxDiffKb * 1024)
            findings.Add("MaxDiffSize", "", "Diff size exceeds policy.", PolicyDecision.Denied);
    }

    /// <summary>Kiểm một file theo thứ tự cố định; đường dẫn không an toàn thì dừng ngay vì mọi luật sau đều dựa vào đường dẫn.</summary>
    private static void CheckFile(ChangedFile file, Rules rules, Findings findings)
    {
        var path = file.Path;
        if (!IsSafePath(path))
        {
            findings.Add(
                "InvalidPath",
                path,
                "A canonical repository-relative path is required.",
                PolicyDecision.Denied
            );
            return;
        }
        CheckControlPaths(path, findings);
        CheckScope(path, rules, findings);
        CheckPathLists(path, rules, findings);
        if (file.SizeBytes > (long)rules.Limits.MaxFileKb * 1024)
            findings.Add(
                "MaxFileSize",
                path,
                "Changed file exceeds size policy.",
                PolicyDecision.Denied
            );
        if (file.Binary && (rules.Policy.DenyBinary || rules.Project?.DenyBinary == true))
            findings.Add("BinaryFile", path, "Binary changes are denied.", PolicyDecision.Denied);
        if (file.Symlink)
            findings.Add(
                "Symlink",
                path,
                "Symlink changes cannot be approved by this policy.",
                PolicyDecision.Denied
            );
    }

    private static void CheckControlPaths(string path, Findings findings)
    {
        if (path.Split('/').Any(p => p.Equals(".git", StringComparison.OrdinalIgnoreCase)))
            findings.Add(
                "GitControlPath",
                path,
                "Git control paths are never writable by a package.",
                PolicyDecision.Denied
            );
        if (path == ".ai-run" || path.StartsWith(".ai-run/", StringComparison.OrdinalIgnoreCase))
            findings.Add(
                "CommittedArtifact",
                path,
                "Run artifacts must remain outside tracked changes.",
                PolicyDecision.Denied
            );
    }

    private static void CheckScope(string path, Rules rules, Findings findings)
    {
        if (rules.FilesScope.Count == 0)
            findings.Add(
                "ReadOnly",
                path,
                "Read-only runs cannot modify repository files.",
                PolicyDecision.Denied
            );
        else if (!Matches(rules.FilesScope, path, false))
            findings.Add(
                "OutOfScope",
                path,
                "Path is outside files_scope.",
                Decision(rules.Policy.OutOfScopeAction)
            );
    }

    /// <summary>Allowlist, denylist và đường dẫn bảo vệ (mặc định + hệ thống + project).</summary>
    private static void CheckPathLists(string path, Rules rules, Findings findings)
    {
        var (policy, project) = (rules.Policy, rules.Project);
        if (
            policy.AllowedPaths is not null && !Matches(policy.AllowedPaths, path, false)
            || project?.AllowedPaths is not null && !Matches(project.AllowedPaths, path, false)
        )
            findings.Add(
                "DisallowedPath",
                path,
                "Path is outside the policy allowlist.",
                PolicyDecision.Denied
            );
        if (Matches(policy.DeniedPaths.Concat(project?.DeniedPaths ?? new()), path, true))
            findings.Add("DeniedPath", path, "Path matches a deny rule.", PolicyDecision.Denied);
        if (
            Matches(
                DefaultProtectedPaths
                    .Concat(policy.ProtectedPaths)
                    .Concat(project?.ProtectedPaths ?? new()),
                path,
                true
            )
        )
            findings.Add(
                "ProtectedPath",
                path,
                "Supply-chain sensitive changes require explicit review.",
                Decision(policy.ProtectedPathAction)
            );
    }

    private static PolicyDecision Decision(PolicyAction action) =>
        action == PolicyAction.Denied ? PolicyDecision.Denied : PolicyDecision.NeedsApproval;

    public static bool IsSafePath(string path) =>
        !string.IsNullOrWhiteSpace(path)
        && !path.StartsWith('/')
        && !path.Contains('\\')
        && !path.Contains(':')
        && !path.Split('/').Any(p => p is ".." or "." or "")
        && !path.Any(c =>
            char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format
        );

    private static bool Matches(IEnumerable<string> patterns, string path, bool ignoreCase)
    {
        var matcher = new Matcher(
            ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
        );
        foreach (var pattern in patterns)
            matcher.AddInclude(pattern);
        return matcher.Match(path).HasMatches;
    }

    public static void Validate(ChangePolicy policy)
    {
        if (
            policy.MaxFilesChanged is < 1 or > 10000
            || policy.MaxLinesChanged < 1
            || policy.MaxFileSizeKb < 1
            || policy.MaxDiffSizeKb is < 1 or > 8192
            || !Enum.IsDefined(policy.OutOfScopeAction)
            || !Enum.IsDefined(policy.ProtectedPathAction)
        )
            throw new InvalidOperationException("Guardrails limits/actions are invalid.");
        foreach (
            var pattern in (policy.AllowedPaths ?? new())
                .Concat(policy.DeniedPaths)
                .Concat(policy.ProtectedPaths)
        )
            if (
                string.IsNullOrWhiteSpace(pattern)
                || pattern.StartsWith('/')
                || pattern.Contains('\\')
                || pattern.Split('/').Contains("..")
            )
                throw new InvalidOperationException(
                    "Guardrails patterns must be nonempty repository-relative globs."
                );
    }
}
