namespace Hrm.Application.Abstractions.Cost;

/// <summary>Allowlist lý do cố định (ngoài các lý do coverage dùng chung với dự báo).</summary>
public static class CostAnomalyReasons
{
    public const string WarmingUp = "warming_up";
    public const string SourceLimit = "source_limit";
    public const string InvalidSource = "invalid_source";
    public const string ProjectNotFound = "project_not_found";
    public const string Busy = "busy";
    public const string StorageFailure = "storage_failure";
    public const string ConcurrentConflict = "concurrent_conflict";
    public const string AggregateOverflow = "aggregate_overflow";
}

/// <summary>Một dòng rollup giờ của project; nhãn là cấu hình kỹ thuật, không phải nội dung.</summary>
public sealed record AnomalyHourlyRow
{
    public DateTime HourUtc { get; init; }
    public string TriggerSource { get; init; } = "";
    public string Model { get; init; } = "";
    public string Tier { get; init; } = "";
    public string Cli { get; init; } = "";
    public int Runs { get; init; }
    public int PricedRuns { get; init; }
    public decimal CostUsd { get; init; }
}

public sealed record AnomalyRunRow
{
    public Guid RunId { get; init; }
    public Guid WorkRequestId { get; init; }
    public string Model { get; init; } = "";
    public string Tier { get; init; } = "";
    public DateTime StartedUtc { get; init; }
    public decimal? CostUsd { get; init; }
}

public sealed record AnomalyCostSample(string Model, string Tier, decimal CostUsd);

/// <summary>Đầu vào thuần của detector: đã gồm đồng hồ UTC, không IO.</summary>
public sealed record AnomalyInput
{
    public Guid TenantId { get; init; }
    public Guid ProjectId { get; init; }
    public DateTime NowUtc { get; init; }
    public IReadOnlyList<CostForecastDay> Days { get; init; } = [];
    public IReadOnlyList<AnomalyHourlyRow> Hourly { get; init; } = [];
    public IReadOnlyList<AnomalyRunRow> RecentRuns { get; init; } = [];
    public IReadOnlyList<AnomalyCostSample> BaselineSamples { get; init; } = [];
    public bool SourceLimitExceeded { get; init; }
}

public sealed record CostAnomalyFinding
{
    public string Rule { get; init; } = "";
    public string SubjectKey { get; init; } = "";
    public DateTime WindowStartUtc { get; init; }
    public string Severity { get; init; } = "";
    public decimal Observed { get; init; }
    public decimal Baseline { get; init; }
    public decimal? Ratio { get; init; }
    public string ExplainJson { get; init; } = "{}";
}

/// <summary>Findings đã sắp xếp xác định; <see cref="SkippedReasons"/> nêu nhóm luật rollup bị bỏ và vì sao.</summary>
public sealed record CostAnomalyResult
{
    public IReadOnlyList<CostAnomalyFinding> Findings { get; init; } = [];
    public IReadOnlyList<string> SkippedReasons { get; init; } = [];
    public string Algorithm { get; init; } = CostAnomalyOptions.AlgorithmVersion;
}

public enum CostAnomalyEvaluationStatus
{
    Created,
    NoChange,
    Skipped,
    Busy,
    Failed,
}

public sealed record CostAnomalyEvaluationResult(
    Guid ProjectId,
    CostAnomalyEvaluationStatus Status,
    int AlertsCreated = 0,
    string? Reason = null
);
