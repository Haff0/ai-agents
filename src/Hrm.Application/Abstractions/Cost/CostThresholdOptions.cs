namespace Hrm.Application.Abstractions.Cost;

public sealed class CostThresholdOptions
{
    public const string SectionName = "Cost:Thresholds";
    public bool Enabled { get; set; }
    public int IntervalSeconds { get; set; } = 60;
    public int MaxTenantsPerCycle { get; set; } = 10;
    public int MaxBudgetsPerTenantBatch { get; set; } = 100;
    public int MaxSubscriptionsPerAlert { get; set; } = 1000;

    public IReadOnlyList<string> Validate(bool force = false)
    {
        if (!Enabled && !force)
            return Array.Empty<string>();
        var errors = new List<string>();
        if (IntervalSeconds is < 1 or > 86400)
            errors.Add("Cost:Thresholds:IntervalSeconds must be in 1..86400.");
        if (MaxTenantsPerCycle is < 1 or > 1000)
            errors.Add("Cost:Thresholds:MaxTenantsPerCycle must be in 1..1000.");
        if (MaxBudgetsPerTenantBatch is < 1 or > 1000)
            errors.Add("Cost:Thresholds:MaxBudgetsPerTenantBatch must be in 1..1000.");
        if (MaxSubscriptionsPerAlert is < 1 or > 5000)
            errors.Add("Cost:Thresholds:MaxSubscriptionsPerAlert must be in 1..5000.");
        return errors;
    }
}
