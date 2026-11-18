using Hrm.Domain.Cost;

namespace Hrm.Application.Abstractions.Cost;

public sealed class CostForecastOptions
{
    public const string SectionName = "Cost:Forecast";

    /// <summary>Cửa sổ nền cố định v1 để mỗi thứ trong tuần có đúng 4 mẫu.</summary>
    public const int BaselineDays = 28;
    public const string AlgorithmVersion = "wma-weekday-winsor-v1";

    public bool Enabled { get; set; }
    public int IntervalSeconds { get; set; } = 300;
    public int MaxTenantsPerCycle { get; set; } = 10;
    public int MaxBudgetsPerTenantBatch { get; set; } = 25;
    public int MinPricedRuns { get; set; } = 20;
    public int MaxRollupRows { get; set; } = 100_000;
    public int MaxCoverageAgeHours { get; set; } = 48;
    public int MaxCurrentCoverageAgeSeconds { get; set; } = 900;
    public int AlertThresholdPercent { get; set; } = 100;
    public string AlertEvidence { get; set; } = CostForecastEvidence.LowerScenario;

    public IReadOnlyList<string> Validate(bool force = false)
    {
        if (!Enabled && !force)
            return Array.Empty<string>();
        var errors = new List<string>();
        CheckRange(errors, nameof(IntervalSeconds), IntervalSeconds, 1, 86400);
        CheckRange(errors, nameof(MaxTenantsPerCycle), MaxTenantsPerCycle, 1, 1000);
        CheckRange(errors, nameof(MaxBudgetsPerTenantBatch), MaxBudgetsPerTenantBatch, 1, 1000);
        CheckRange(errors, nameof(MinPricedRuns), MinPricedRuns, 1, 1_000_000);
        CheckRange(errors, nameof(MaxRollupRows), MaxRollupRows, 1, 1_000_000);
        CheckRange(errors, nameof(MaxCoverageAgeHours), MaxCoverageAgeHours, 1, 168);
        CheckRange(
            errors,
            nameof(MaxCurrentCoverageAgeSeconds),
            MaxCurrentCoverageAgeSeconds,
            1,
            3600
        );
        CheckRange(errors, nameof(AlertThresholdPercent), AlertThresholdPercent, 1, 100);
        if (!CostForecastEvidence.IsValid(AlertEvidence))
            errors.Add("Cost:Forecast:AlertEvidence must be LowerScenario or ExpectedScenario.");
        return errors;
    }

    private static void CheckRange(List<string> errors, string name, int value, int min, int max)
    {
        if (value < min || value > max)
            errors.Add($"{SectionName}:{name} must be in {min}..{max}.");
    }
}
