namespace Hrm.Application.Abstractions.Cost;

public static class CostAnomalySensitivities
{
    public const string Low = "Low";
    public const string Medium = "Medium";
    public const string High = "High";

    public static bool IsValid(string? value) => value is Low or Medium or High;
}

public sealed class CostAnomalyOptions
{
    public const string SectionName = "Cost:Anomaly";

    /// <summary>Cửa sổ nền cố định v1: cùng giờ-trong-ngày của 14 ngày trước.</summary>
    public const int BaselineDays = 14;
    public const string AlgorithmVersion = "mad-ratio-hourly-v1";

    public bool Enabled { get; set; }
    public int IntervalSeconds { get; set; } = 300;
    public int MaxTenantsPerCycle { get; set; } = 10;
    public int MaxProjectsPerTenantBatch { get; set; } = 25;
    public string Sensitivity { get; set; } = CostAnomalySensitivities.Medium;
    public int WarmupActiveDays { get; set; } = 7;
    public decimal MinHourlyUsd { get; set; } = 1m;
    public decimal MinDeltaUsd { get; set; } = 1m;
    public decimal NewSourceMinUsd { get; set; } = 5m;
    public int RetryWindowMinutes { get; set; } = 60;
    public int RetryRunThreshold { get; set; } = 10;
    public int MinSamples { get; set; } = 30;
    public decimal MinSingleRunUsd { get; set; } = 1m;
    public int MinRuns { get; set; } = 10;
    public int MaxRollupRows { get; set; } = 100_000;
    public int MaxBaselineRuns { get; set; } = 20_000;
    public int MaxRecentRuns { get; set; } = 5_000;
    public int MaxFindingsPerProject { get; set; } = 20;
    public int MaxCoverageAgeHours { get; set; } = 48;
    public int MaxCurrentCoverageAgeSeconds { get; set; } = 900;

    /// <summary>Hệ số lần so với median nền tối thiểu cho luật chi theo nguồn.</summary>
    public decimal EffectiveMinRatio =>
        Sensitivity switch
        {
            CostAnomalySensitivities.Low => 5m,
            CostAnomalySensitivities.High => 2m,
            _ => 3m,
        };

    /// <summary>Robust z tối thiểu (khi MAD &gt; 0) cho luật chi theo nguồn.</summary>
    public decimal EffectiveZThreshold =>
        Sensitivity switch
        {
            CostAnomalySensitivities.Low => 8m,
            CostAnomalySensitivities.High => 4m,
            _ => 6m,
        };

    public IReadOnlyList<string> Validate(bool force = false)
    {
        if (!Enabled && !force)
            return Array.Empty<string>();
        var errors = new List<string>();
        CheckRange(errors, nameof(IntervalSeconds), IntervalSeconds, 1, 86400);
        CheckRange(errors, nameof(MaxTenantsPerCycle), MaxTenantsPerCycle, 1, 1000);
        CheckRange(errors, nameof(MaxProjectsPerTenantBatch), MaxProjectsPerTenantBatch, 1, 1000);
        CheckRange(errors, nameof(WarmupActiveDays), WarmupActiveDays, 1, BaselineDays);
        CheckRange(errors, nameof(RetryWindowMinutes), RetryWindowMinutes, 1, 1440);
        CheckRange(errors, nameof(RetryRunThreshold), RetryRunThreshold, 2, 10_000);
        CheckRange(errors, nameof(MinSamples), MinSamples, 5, 100_000);
        CheckRange(errors, nameof(MinRuns), MinRuns, 1, 1_000_000);
        CheckRange(errors, nameof(MaxRollupRows), MaxRollupRows, 1, 1_000_000);
        CheckRange(errors, nameof(MaxBaselineRuns), MaxBaselineRuns, MinSamples, 200_000);
        CheckRange(errors, nameof(MaxRecentRuns), MaxRecentRuns, 1, 100_000);
        CheckRange(errors, nameof(MaxFindingsPerProject), MaxFindingsPerProject, 1, 200);
        CheckRange(errors, nameof(MaxCoverageAgeHours), MaxCoverageAgeHours, 1, 168);
        CheckRange(
            errors,
            nameof(MaxCurrentCoverageAgeSeconds),
            MaxCurrentCoverageAgeSeconds,
            1,
            3600
        );
        CheckMoney(errors, nameof(MinHourlyUsd), MinHourlyUsd);
        CheckMoney(errors, nameof(MinDeltaUsd), MinDeltaUsd);
        CheckMoney(errors, nameof(NewSourceMinUsd), NewSourceMinUsd);
        CheckMoney(errors, nameof(MinSingleRunUsd), MinSingleRunUsd);
        if (!CostAnomalySensitivities.IsValid(Sensitivity))
            errors.Add("Cost:Anomaly:Sensitivity must be Low, Medium or High.");
        return errors;
    }

    private static void CheckRange(List<string> errors, string name, int value, int min, int max)
    {
        if (value < min || value > max)
            errors.Add($"{SectionName}:{name} must be in {min}..{max}.");
    }

    private static void CheckMoney(List<string> errors, string name, decimal value)
    {
        if (value <= 0 || value > 1_000_000m)
            errors.Add($"{SectionName}:{name} must be in (0, 1000000].");
    }
}
