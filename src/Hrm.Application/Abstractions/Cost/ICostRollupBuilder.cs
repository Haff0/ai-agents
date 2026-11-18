namespace Hrm.Application.Abstractions.Cost;

public interface ICostRollupBuilder
{
    Task<CostRollupRangeResult> RebuildRangeAsync(
        Guid tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct
    );
    Task<CostRollupDayResult> RebuildDayAsync(Guid tenantId, DateTime dayUtc, CancellationToken ct);
    Task<int> CleanupAsync(Guid tenantId, CancellationToken ct);
}
