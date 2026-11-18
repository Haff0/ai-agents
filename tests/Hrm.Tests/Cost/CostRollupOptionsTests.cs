using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Retention;

namespace Hrm.Tests.Cost;

public sealed class CostRollupOptionsTests
{
    private static readonly DateTime Day = new(2026, 10, 29, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void DisabledJobDoesNotChangeStartupButManualRebuildValidatesItsPolicy()
    {
        var options = new CostRollupOptions { MaxRunsPerDay = -1 };
        var retention = new RetentionOptions { HardDeleteDays = 1 };
        Assert.Empty(options.Validate(retention));
        Assert.NotEmpty(options.Validate(retention, force: true));
        options.Enabled = true;
        Assert.NotEmpty(options.Validate(retention));
    }

    [Fact]
    public void DefaultRetentionIsSafeAndDisabledSourceDeletionDoesNotImposeAHardDeleteHorizon()
    {
        var options = new CostRollupOptions { Enabled = true };
        Assert.Empty(options.Validate(new RetentionOptions()));
        Assert.Empty(
            options.Validate(new RetentionOptions { Enabled = false, HardDeleteDays = 1 })
        );
        Assert.Empty(options.Validate(new RetentionOptions { HardDeleteDays = 0 }));
        Assert.NotEmpty(
            options.Validate(new RetentionOptions { HardDeleteDays = options.RollupRetentionDays })
        );
    }

    [Fact]
    public void RebuildWindowRequiresWholeUtcDaysAndNeverClampsOutsideRetainedBounds()
    {
        var options = new CostRollupOptions();
        Assert.Empty(options.ValidateRange(Day.AddDays(-1), Day.AddDays(1), Day.AddHours(12)));
        Assert.Empty(options.ValidateRange(Day.AddDays(-180), Day.AddDays(-179), Day));
        Assert.NotEmpty(options.ValidateRange(Day.AddDays(-181), Day.AddDays(-180), Day));
        Assert.NotEmpty(options.ValidateRange(Day.AddDays(-31), Day.AddDays(1), Day));
        Assert.NotEmpty(options.ValidateRange(Day, Day.AddDays(2), Day));
        Assert.NotEmpty(options.ValidateRange(Day.AddHours(1), Day.AddDays(1), Day));
        Assert.NotEmpty(
            options.ValidateRange(
                DateTime.SpecifyKind(Day, DateTimeKind.Local),
                Day.AddDays(1),
                Day
            )
        );
        Assert.NotEmpty(options.ValidateRange(Day, Day, Day));
    }

    [Fact]
    public void BusyOrFailedDaysCannotBeReportedAsAnAllSuccessfulRange()
    {
        var result = new CostRollupRangeResult(
            Guid.NewGuid(),
            Day,
            Day.AddDays(2),
            new[]
            {
                new CostRollupDayResult(Day, CostRollupDayStatus.Completed),
                new CostRollupDayResult(Day.AddDays(1), CostRollupDayStatus.Busy),
            }
        );
        Assert.False(result.Succeeded);
        Assert.Equal(1, result.CompletedDays);
        Assert.Equal(1, result.BusyDays);
        Assert.Equal(0, result.FailedDays);
    }

    [Fact]
    public void SuccessRequiresCompleteDistinctCoverageOfTheRequestedUtcDays()
    {
        var id = Guid.NewGuid();
        var first = new CostRollupDayResult(Day, CostRollupDayStatus.Completed);
        var second = new CostRollupDayResult(Day.AddDays(1), CostRollupDayStatus.Completed);
        CostRollupRangeResult Range(params CostRollupDayResult[] days) =>
            new(id, Day, Day.AddDays(2), days);

        Assert.True(Range(first, second).Succeeded);
        Assert.True(Range(second, first).Succeeded);
        Assert.False(Range(first).Succeeded);
        Assert.False(Range().Succeeded);
        Assert.False(Range(first, first).Succeeded);
        Assert.False(Range(first, second, second).Succeeded);
        Assert.False(Range(first, second with { DayUtc = Day.AddDays(2) }).Succeeded);
        Assert.False(Range(first, second with { DayUtc = Day.AddDays(-1) }).Succeeded);
        Assert.False(Range(first, second with { DayUtc = Day.AddHours(1) }).Succeeded);
        Assert.False(
            Range(
                first,
                second with
                {
                    DayUtc = DateTime.SpecifyKind(Day.AddDays(1), DateTimeKind.Local),
                }
            ).Succeeded
        );
        Assert.False(Range(first, second with { Status = CostRollupDayStatus.Failed }).Succeeded);
        Assert.False((Range(first, second) with { FromUtc = Day.AddHours(1) }).Succeeded);
        Assert.False((Range(first, second) with { FromUtc = Day.AddDays(2) }).Succeeded);
        Assert.False(
            (
                Range(first, second) with
                {
                    ToUtc = DateTime.SpecifyKind(Day.AddDays(2), DateTimeKind.Unspecified),
                }
            ).Succeeded
        );
    }
}
