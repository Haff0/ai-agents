using Hrm.Application.Abstractions.Retention;

namespace Hrm.Application.Abstractions.Cost;

public sealed class CostRollupOptions
{
    public const string SectionName = "Cost:Rollup";
    public const int AbsoluteMaxRunsPerDay = 1_000_000;
    public const int AbsoluteMaxRangeDays = 31;
    public const int DefaultMaxRunsPerDay = 100_000;

    public bool Enabled { get; set; }
    public int IntervalSeconds { get; set; } = 300;
    public int MaxTenantsPerCycle { get; set; } = 10;
    public int HistoryDaysPerTenant { get; set; } = 1;
    public int MaxRunsPerDay { get; set; } = DefaultMaxRunsPerDay;
    public int RollupRetentionDays { get; set; } = 180;
    public int MaxRebuildDays { get; set; } = AbsoluteMaxRangeDays;
    public int CleanupBatchSize { get; set; } = 1000;

    /// <summary>Không làm ứng dụng cũ fail khi job tắt; CLI bắt buộc force validation trước truy vấn.</summary>
    public IReadOnlyList<string> Validate(RetentionOptions retention, bool force = false)
    {
        if (!Enabled && !force)
            return Array.Empty<string>();
        var errors = new List<string>();
        if (IntervalSeconds is < 1 or > 86400)
            errors.Add("Cost:Rollup:IntervalSeconds must be in 1..86400.");
        if (MaxTenantsPerCycle is < 1 or > 1000)
            errors.Add("Cost:Rollup:MaxTenantsPerCycle must be in 1..1000.");
        if (HistoryDaysPerTenant is < 1 or > AbsoluteMaxRangeDays)
            errors.Add("Cost:Rollup:HistoryDaysPerTenant must be in 1..31.");
        if (MaxRunsPerDay is < 1 or > AbsoluteMaxRunsPerDay)
            errors.Add("Cost:Rollup:MaxRunsPerDay must be in 1..1000000.");
        if (RollupRetentionDays is < 1 or > RetentionOptions.MaxDays)
            errors.Add("Cost:Rollup:RollupRetentionDays must be in 1..36500.");
        if (MaxRebuildDays is < 1 or > AbsoluteMaxRangeDays)
            errors.Add("Cost:Rollup:MaxRebuildDays must be in 1..31.");
        if (CleanupBatchSize is < 1 or > 5000)
            errors.Add("Cost:Rollup:CleanupBatchSize must be in 1..5000.");
        if (
            retention.Enabled
            && retention.HardDeleteDays > 0
            && retention.HardDeleteDays <= RollupRetentionDays
        )
            errors.Add("Source HardDeleteDays must exceed the rollup retained horizon.");
        return errors;
    }

    /// <summary>Khoảng ngày UTC nửa mở và nằm trong horizon giữ nguồn, không tự clamp phạm vi.</summary>
    public IReadOnlyList<string> ValidateRange(DateTime fromUtc, DateTime toUtc, DateTime nowUtc)
    {
        var errors = new List<string>();
        if (
            fromUtc.Kind != DateTimeKind.Utc
            || toUtc.Kind != DateTimeKind.Utc
            || nowUtc.Kind != DateTimeKind.Utc
        )
            errors.Add("Rollup range and clock must be UTC.");
        if (fromUtc.TimeOfDay != TimeSpan.Zero || toUtc.TimeOfDay != TimeSpan.Zero)
            errors.Add("Rollup range must use whole UTC days.");
        if (fromUtc >= toUtc)
            errors.Add("Rollup range requires from < to.");
        if (
            MaxRebuildDays is < 1 or > AbsoluteMaxRangeDays
            || toUtc - fromUtc > TimeSpan.FromDays(MaxRebuildDays)
        )
            errors.Add("Rollup range exceeds its maximum number of days.");
        if (
            RollupRetentionDays is < 1 or > RetentionOptions.MaxDays
            || nowUtc.Date.Ticks < TimeSpan.FromDays(RollupRetentionDays).Ticks
            || nowUtc.Date == DateTime.MaxValue.Date
        )
        {
            errors.Add("Rollup horizon cannot be represented safely.");
            return errors;
        }
        if (fromUtc < nowUtc.Date.AddDays(-RollupRetentionDays) || toUtc > nowUtc.Date.AddDays(1))
            errors.Add("Rollup range must remain inside the retained UTC horizon.");
        return errors;
    }
}
