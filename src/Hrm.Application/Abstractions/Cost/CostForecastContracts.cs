using Hrm.Domain.Cost;

namespace Hrm.Application.Abstractions.Cost;

public enum CostForecastStatus
{
    Sufficient,
    InsufficientData,
    Skipped,
    Busy,
    Failed,
}

/// <summary>Allowlist lý do cố định, không chứa exception, SQL hay ScopeKey thô.</summary>
public static class CostForecastReasons
{
    public const string CoverageMissing = "coverage_missing";
    public const string CoverageStale = "coverage_stale";
    public const string CoverageIncomplete = "coverage_incomplete";
    public const string InvalidCoverage = "invalid_coverage";
    public const string InsufficientDays = "insufficient_days";
    public const string InsufficientRuns = "insufficient_runs";
    public const string UnpricedRuns = "unpriced_runs";
    public const string TriggerCoverageIncomplete = "trigger_coverage_incomplete";
    public const string ScheduledEstimateUnavailable = "scheduled_estimate_unavailable";
    public const string SourceLimit = "source_limit";
    public const string InvalidSource = "invalid_source";
    public const string AggregateOverflow = "aggregate_overflow";
    public const string PolicyDisabled = "policy_disabled";
    public const string UnsupportedScope = "unsupported_scope";
    public const string UnlimitedUsd = "unlimited_usd";
    public const string NonPositiveCap = "non_positive_cap";
    public const string ClosedOrInvalidPeriod = "closed_or_invalid_period";
    public const string BudgetNotFound = "budget_not_found";
    public const string Busy = "busy";
    public const string StorageFailure = "storage_failure";
    public const string ConcurrentConflict = "concurrent_conflict";
    public const int MaxReasons = 16;
}

public enum CostForecastCoverageState
{
    Missing,
    Partial,
    Complete,
    Invalid,
}

/// <summary>Tổng hợp một ngày UTC của một project, kèm trạng thái marker của tenant/ngày đó.</summary>
public sealed record CostForecastDay
{
    public DateTime DayUtc { get; init; }
    public CostForecastCoverageState Coverage { get; init; }
    public DateTime? ReadThroughUtc { get; init; }
    public DateTime? CompletedUtc { get; init; }
    public int Runs { get; init; }
    public int PricedRuns { get; init; }
    public decimal CostUsd { get; init; }
    public int ScheduleRuns { get; init; }
    public int UnknownRuns { get; init; }
}

/// <summary>Đầu vào thuần của forecaster, đã gồm đồng hồ UTC; không có IO hay giờ hệ thống.</summary>
public sealed record CostForecastInput
{
    public BudgetScope Scope { get; init; }
    public string ScopeKey { get; init; } = "";
    public DateTime? PeriodStartUtc { get; init; }
    public DateTime? PeriodEndUtc { get; init; }
    public decimal? LimitUsd { get; init; }
    public DateTime NowUtc { get; init; }
    public bool HasActiveSchedule { get; init; }
    public bool SourceLimitExceeded { get; init; }
    public IReadOnlyList<CostForecastDay> Days { get; init; } = [];
}

public sealed record CostForecastRequest(Guid TenantId, Guid BudgetId, DateTime NowUtc);

/// <summary>
/// Kịch bản cơ học low/expected/high (không phải khoảng tin cậy). Khi <see cref="Status"/> không phải
/// Sufficient mọi con số dự báo là null; số liệu quan sát vẫn có để giải thích.
/// </summary>
public sealed record CostForecastResult
{
    public CostForecastStatus Status { get; init; }
    public bool InsufficientData => Status == CostForecastStatus.InsufficientData;
    public IReadOnlyList<string> Reasons { get; init; } = [];
    public decimal? LowUsd { get; init; }
    public decimal? ExpectedUsd { get; init; }
    public decimal? HighUsd { get; init; }
    public decimal? DailyBurnUsd { get; init; }
    public DateTime? ExpectedExhaustionUtc { get; init; }
    public DateTime? DataAsOfUtc { get; init; }
    public decimal ObservedKnownUsd { get; init; }
    public int? BaselineRuns { get; init; }
    public int? BaselinePricedRuns { get; init; }
    public int? PeriodRuns { get; init; }
    public int? PeriodPricedRuns { get; init; }
    public decimal? UnpricedRatio { get; init; }
    public int ClippedDays { get; init; }
    public string Algorithm { get; init; } = CostForecastOptions.AlgorithmVersion;
    public string Lineage { get; init; } = CostForecastLineage.Value;

    public static CostForecastResult Skipped(string reason) =>
        new() { Status = CostForecastStatus.Skipped, Reasons = [reason] };

    public static CostForecastResult Unavailable(CostForecastStatus status, string reason) =>
        new() { Status = status, Reasons = [reason] };
}

public static class CostForecastLineage
{
    /// <summary>Phạm vi dữ liệu thực: AgentRun JOIN WorkRequest theo StartedUtc, không phải toàn bộ chi phí AI.</summary>
    public const string Value = "agent_run_work_request_started_utc_v1";
}

public enum CostForecastEvaluationStatus
{
    Created,
    NoChange,
    Skipped,
    InsufficientData,
    Busy,
    Failed,
}

public sealed record CostForecastEvaluationResult(
    Guid BudgetId,
    CostForecastEvaluationStatus Status,
    string? Reason = null
);
