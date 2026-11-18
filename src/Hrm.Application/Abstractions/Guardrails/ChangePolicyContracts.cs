namespace Hrm.Application.Abstractions.Guardrails;

public enum PolicyDecision
{
    Allowed,
    NeedsApproval,
    Denied,
}

public enum PolicyAction
{
    NeedsApproval,
    Denied,
}

public sealed record PolicyViolation(string Rule, string Path, string Detail);

public sealed record PolicyVerdict(
    PolicyDecision Decision,
    IReadOnlyList<PolicyViolation> Violations
)
{
    public static PolicyVerdict Allowed { get; } =
        new(PolicyDecision.Allowed, Array.Empty<PolicyViolation>());
}

public sealed record ChangedFile(
    string Path,
    long AddedLines,
    long DeletedLines,
    long SizeBytes,
    bool Binary = false,
    bool Symlink = false
);

public sealed record ChangeSet(IReadOnlyList<ChangedFile> Files, long DiffBytes);

public class ChangePolicy
{
    public const string SectionName = "Guardrails";
    public List<string>? AllowedPaths { get; set; }
    public List<string> DeniedPaths { get; set; } = new();
    public List<string> ProtectedPaths { get; set; } = new();
    public int MaxFilesChanged { get; set; } = 50;
    public int MaxLinesChanged { get; set; } = 2000;
    public int MaxFileSizeKb { get; set; } = 512;
    public int MaxDiffSizeKb { get; set; } = 2048;
    public bool DenyBinary { get; set; } = true;
    public PolicyAction OutOfScopeAction { get; set; } = PolicyAction.NeedsApproval;
    public PolicyAction ProtectedPathAction { get; set; } = PolicyAction.NeedsApproval;
}

/// <summary>Project overrides add restrictions; they cannot loosen system policy.</summary>
public sealed class ProjectChangePolicy
{
    public List<string>? AllowedPaths { get; set; }
    public List<string> DeniedPaths { get; set; } = new();
    public List<string> ProtectedPaths { get; set; } = new();
    public int? MaxFilesChanged { get; set; }
    public int? MaxLinesChanged { get; set; }
    public int? MaxFileSizeKb { get; set; }
    public int? MaxDiffSizeKb { get; set; }
    public bool? DenyBinary { get; set; }
}

public interface IChangePolicyEvaluator
{
    PolicyVerdict Evaluate(
        ChangeSet changes,
        ChangePolicy policy,
        IReadOnlyList<string> filesScope,
        ProjectChangePolicy? project = null
    );
}

public sealed record WorkspacePolicyReport(PolicyVerdict Verdict, string Patch);

public interface IWorkspaceChangeGuard
{
    Task<WorkspacePolicyReport> EvaluateAsync(
        string workspacePath,
        string baseCommit,
        IReadOnlyList<string> filesScope,
        ProjectChangePolicy? project,
        CancellationToken ct
    );
    Task RestoreAsync(string workspacePath, string baseCommit, CancellationToken ct);
}

public sealed class ChangePolicyException(PolicyVerdict verdict)
    : Exception(
        $"PolicyViolation: {verdict.Decision} ({verdict.Violations.Count} rule violation(s))."
    )
{
    public PolicyVerdict Verdict { get; } = verdict;
}
