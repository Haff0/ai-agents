using Hrm.Domain.Tasks;

namespace Hrm.Application.Abstractions.Reviews;

public sealed record ReviewRoundInfo(
    Guid Id,
    int Index,
    string TriggerKind,
    string State,
    string Outcome,
    string HeadSha,
    string? CommitSha,
    decimal BudgetUsd,
    decimal? CostUsd,
    string? SnapshotHash,
    string? ApprovedBy,
    DateTime? ApprovalExpiresUtc,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    string? Snapshot = null
);

public sealed record ReviewDecisionResult(string Outcome, ReviewRoundInfo? Round = null);

public interface IReviewRoundService
{
    Task<IReadOnlyList<ReviewRoundInfo>> ListAsync(Guid requestId, CancellationToken ct);
    Task<ReviewRoundInfo?> GetAsync(Guid requestId, Guid roundId, CancellationToken ct);
    Task<ReviewDecisionResult> DecideAsync(
        Guid requestId,
        Guid roundId,
        string hash,
        string actor,
        bool approve,
        string correlationId,
        CancellationToken ct
    );
    Task<ReviewDecisionResult> CancelAsync(
        Guid requestId,
        Guid roundId,
        string actor,
        string correlationId,
        CancellationToken ct
    );
}

public interface IReviewRoundBudgetReader
{
    Task<decimal> ReadCapAsync(
        Guid tenantId,
        Guid projectId,
        Guid requestId,
        Guid roundId,
        CancellationToken ct
    );
}
