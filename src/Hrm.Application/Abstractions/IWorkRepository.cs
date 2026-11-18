using Hrm.Domain.Tasks;

namespace Hrm.Application.Abstractions;

public interface IWorkRepository
{
    Task<IReadOnlyList<Hrm.Domain.Repositories.WorkRequestRepo>> GetRepositoriesAsync(
        Guid id,
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyList<Hrm.Domain.Repositories.WorkRequestRepo>>([]);
    Task AddAsync(WorkRequest entity, CancellationToken ct);
    Task<WorkRequest?> GetAsync(Guid id, CancellationToken ct);
    Task UpdateAsync(WorkRequest entity, CancellationToken ct);
    Task AddRunAsync(AgentRun run, CancellationToken ct);
    Task UpdateRunAsync(AgentRun run, CancellationToken ct);

    /// <summary>Fresh, untracked status read (safe for polling long-lived streams).</summary>
    Task<(WorkRequestStatus Status, string? Summary, DateTime UpdatedUtc)?> GetStatusAsync(
        Guid id,
        CancellationToken ct
    );
    Task<WorkRequest?> GetByIdempotencyKeyAsync(string key, CancellationToken ct);
    Task<(IReadOnlyList<WorkRequest> Items, int Total)> ListAsync(
        WorkRequestStatus? status,
        int skip,
        int take,
        CancellationToken ct
    );
    Task<IReadOnlyList<RepairAttempt>> GetRepairAttemptsAsync(
        Guid workRequestId,
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyList<RepairAttempt>>(Array.Empty<RepairAttempt>());
    Task<IReadOnlyList<ReviewRound>> GetReviewRoundsAsync(
        Guid workRequestId,
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyList<ReviewRound>>(Array.Empty<ReviewRound>());
    Task<IReadOnlyList<AgentRun>> GetRunsAsync(Guid workRequestId, CancellationToken ct);
    Task<IReadOnlyList<CandidateRun>> GetCandidatesAsync(
        Guid workRequestId,
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyList<CandidateRun>>(Array.Empty<CandidateRun>());
}
