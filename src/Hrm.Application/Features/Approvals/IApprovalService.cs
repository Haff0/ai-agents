using Hrm.Application.Abstractions.Guardrails;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Approvals;

public sealed record ApprovalInfo(
    Guid Id,
    Guid WorkRequestId,
    ApprovalStage Stage,
    ApprovalDecision Decision,
    string Snapshot,
    string SnapshotHash,
    string Reasons,
    DateTime ExpiresUtc,
    string? DecidedBy,
    DateTime? DecidedUtc,
    string? DecisionReason
);

/// <summary>Reviewed artifact is immutable; its hash is bound to the base commit, diff and validated run summary.</summary>
public sealed record DiffApprovalPayload(string BaseCommit, string Patch, string Summary)
{
    public IReadOnlyList<Hrm.Application.Abstractions.MultiRepo.MultiRepoDiff>? RepoDiffs { get; init; }
    public bool IndependentReviewPassed { get; init; }
    public IReadOnlyList<string>? FilesScope { get; init; }
    public IReadOnlyList<PolicyViolation>? PolicyViolations { get; init; }

    public bool SameArtifact(DiffApprovalPayload other) =>
        BaseCommit == other.BaseCommit
        && Patch == other.Patch
        && Summary == other.Summary
        && (FilesScope ?? new[] { "**" }).SequenceEqual(other.FilesScope ?? new[] { "**" })
        && System.Text.Json.JsonSerializer.Serialize(RepoDiffs)
            == System.Text.Json.JsonSerializer.Serialize(other.RepoDiffs);
}

public enum ApprovalOperationOutcome
{
    Ok,
    NotFound,
    Conflict,
    Forbidden,
}

public sealed record ApprovalOperationResult(
    ApprovalOperationOutcome Outcome,
    ApprovalInfo? Approval = null,
    string? Error = null
);

public interface IApprovalService
{
    Task<ApprovalInfo?> GetLatestAsync(Guid workRequestId, CancellationToken ct);
    Task<string?> GetApprovedPlanAsync(Guid workRequestId, CancellationToken ct);
    Task<string?> GetApprovedDiffSummaryAsync(Guid workRequestId, CancellationToken ct);
    Task<DiffApprovalPayload?> GetApprovedDiffAsync(Guid workRequestId, CancellationToken ct) =>
        Task.FromResult<DiffApprovalPayload?>(null);

    /// <summary>Persists snapshot and puts request into AwaitingApproval in one transaction.</summary>
    Task RequestPlanAsync(WorkRequest request, string plan, CancellationToken ct);
    Task RequestDiffAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        IReadOnlyList<string> reasons,
        CancellationToken ct
    );

    /// <summary>Idempotent decision; approved requests are re-enqueued via the transactional outbox.</summary>
    Task<ApprovalOperationResult> DecideAsync(
        Guid workRequestId,
        string expectedHash,
        bool approve,
        string actor,
        string? reason,
        string correlationId,
        CancellationToken ct
    );
    Task<int> ExpireDueAsync(CancellationToken ct);
}

/// <summary>Expected control-flow interruption: a plan is durably stored and Worker must not finalize this run.</summary>
public sealed class ApprovalPausedException : Exception
{
    public ApprovalPausedException()
        : base("WorkRequest is awaiting human approval.") { }
}
