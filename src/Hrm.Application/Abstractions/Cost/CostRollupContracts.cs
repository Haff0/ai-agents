namespace Hrm.Application.Abstractions.Cost;

/// <summary>Một fact AgentRun sau join WorkRequest và kiểm tenant, không chứa nội dung task hoặc prompt.</summary>
public sealed record CostRollupSourceRow(
    Guid RunId,
    Guid TenantId,
    Guid ProjectId,
    DateTime StartedUtc,
    string? TriggerSource,
    string Model,
    string Tier,
    string Cli,
    decimal? CostUsd,
    long? InputTokens,
    long? OutputTokens
);

public enum CostRollupDayStatus
{
    Completed,
    Busy,
    Failed,
}

public sealed record CostRollupDayResult(
    DateTime DayUtc,
    CostRollupDayStatus Status,
    int SourceRuns = 0,
    int PricedRuns = 0,
    decimal KnownCostUsd = 0,
    int RowsWritten = 0,
    string? ErrorCode = null
);

public sealed record CostRollupRangeResult(
    Guid TenantId,
    DateTime FromUtc,
    DateTime ToUtc,
    IReadOnlyList<CostRollupDayResult> Days
)
{
    public int CompletedDays => Days.Count(x => x.Status == CostRollupDayStatus.Completed);
    public int BusyDays => Days.Count(x => x.Status == CostRollupDayStatus.Busy);
    public int FailedDays => Days.Count(x => x.Status == CostRollupDayStatus.Failed);
    public bool Succeeded
    {
        get
        {
            if (
                TenantId == Guid.Empty
                || FromUtc.Kind != DateTimeKind.Utc
                || ToUtc.Kind != DateTimeKind.Utc
                || FromUtc.TimeOfDay != TimeSpan.Zero
                || ToUtc.TimeOfDay != TimeSpan.Zero
                || FromUtc >= ToUtc
                || Days is null
            )
                return false;

            var expectedDays = (ToUtc - FromUtc).Ticks / TimeSpan.TicksPerDay;
            if (Days.Count != expectedDays)
                return false;

            var seen = new HashSet<DateTime>();
            foreach (var day in Days)
            {
                if (
                    day is null
                    || day.Status != CostRollupDayStatus.Completed
                    || day.DayUtc.Kind != DateTimeKind.Utc
                    || day.DayUtc.TimeOfDay != TimeSpan.Zero
                    || day.DayUtc < FromUtc
                    || day.DayUtc >= ToUtc
                    || !seen.Add(day.DayUtc)
                )
                    return false;
            }
            return true;
        }
    }
}

public sealed class CostRollupLimitExceededException(int limit)
    : InvalidOperationException("Rollup source exceeds its bounded daily row limit.")
{
    public int Limit { get; } = limit;
}
