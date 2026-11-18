using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Cost;

namespace Hrm.Tests.Cost;

/// <summary>Dữ liệu tổng hợp cho forecaster thuần: Month 2026-10, hôm nay thứ Sáu 2026-10-30 12:00 UTC.</summary>
internal static class ForecastTestData
{
    internal static readonly DateTime Now = new(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);
    internal static readonly DateTime MonthStart = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
    internal static readonly DateTime MonthEnd = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    internal static CostForecastInput Month(
        Func<DateTime, decimal>? cost = null,
        decimal? limit = 300m,
        DateTime? now = null,
        decimal todayCost = 4m
    )
    {
        var at = now ?? Now;
        var days = Enumerable
            .Range(0, (at.Date - MonthStart).Days)
            .Select(offset => ClosedDay(MonthStart.AddDays(offset), cost, at))
            .Append(OpenDay(at, todayCost))
            .ToList();
        return new()
        {
            Scope = BudgetScope.Month,
            ScopeKey = "2026-10",
            PeriodStartUtc = MonthStart,
            PeriodEndUtc = MonthEnd,
            LimitUsd = limit,
            NowUtc = at,
            Days = days,
        };
    }

    internal static CostForecastDay ClosedDay(
        DateTime day,
        Func<DateTime, decimal>? cost,
        DateTime now
    ) =>
        new()
        {
            DayUtc = day,
            Coverage = CostForecastCoverageState.Complete,
            ReadThroughUtc = day.AddDays(1),
            CompletedUtc = now.AddHours(-1),
            Runs = 2,
            PricedRuns = 2,
            CostUsd = cost?.Invoke(day) ?? 10m,
        };

    internal static CostForecastDay OpenDay(DateTime now, decimal cost) =>
        new()
        {
            DayUtc = now.Date,
            Coverage = CostForecastCoverageState.Partial,
            ReadThroughUtc = now.AddMinutes(-5),
            CompletedUtc = now.AddMinutes(-5),
            Runs = 1,
            PricedRuns = 1,
            CostUsd = cost,
        };

    internal static CostForecastInput Edit(
        CostForecastInput input,
        DateTime day,
        Func<CostForecastDay, CostForecastDay> change
    ) => input with { Days = input.Days.Select(d => d.DayUtc == day ? change(d) : d).ToList() };

    internal static CostForecastOptions Options() => new();
}

public sealed class CostForecastTests
{
    private static readonly DateTime Today = ForecastTestData.Now.Date;

    [Fact]
    public void Constant_history_gives_linear_projection_with_ordered_quantized_scenarios()
    {
        var result = CostForecaster.Forecast(ForecastTestData.Month(), ForecastTestData.Options());

        Assert.Equal(CostForecastStatus.Sufficient, result.Status);
        Assert.False(result.InsufficientData);
        Assert.Empty(result.Reasons);
        // 29 ngày đóng x 10 + 4 đã đọc hôm nay = 294; còn 12h05m hôm nay (725/1440 ngày) + trọn 10-31.
        Assert.Equal(294m, result.ObservedKnownUsd);
        Assert.Equal(309.034722m, result.ExpectedUsd!.Value, 6);
        Assert.Equal(309.034722m, result.LowUsd!.Value);
        Assert.Equal(309.034723m, result.HighUsd!.Value);
        Assert.Equal(10m, result.DailyBurnUsd);
        Assert.Equal(ForecastTestData.Now.AddMinutes(-5), result.DataAsOfUtc);
        Assert.Equal(CostForecastLineage.Value, result.Lineage);
        Assert.Equal(CostForecastOptions.AlgorithmVersion, result.Algorithm);
    }

    [Fact]
    public void Scenario_values_have_at_most_six_decimals_and_keep_order()
    {
        var result = CostForecaster.Forecast(
            ForecastTestData.Month(day => Math.Round(10m + day.Day / 7m, 6)),
            ForecastTestData.Options()
        );

        Assert.Equal(CostForecastStatus.Sufficient, result.Status);
        Assert.True(result.LowUsd <= result.ExpectedUsd && result.ExpectedUsd <= result.HighUsd);
        foreach (
            var value in new[]
            {
                result.LowUsd!.Value,
                result.ExpectedUsd!.Value,
                result.HighUsd!.Value,
            }
        )
            Assert.Equal(decimal.Round(value, 6), value);
    }

    [Fact]
    public void Exhaustion_is_interpolated_inside_the_first_segment_that_reaches_the_cap()
    {
        var result = CostForecaster.Forecast(ForecastTestData.Month(), ForecastTestData.Options());

        // Tích lũy 299.0347 cuối hôm nay; 0.965278 còn thiếu / 10 mỗi ngày => 02:19:00 ngày 10-31.
        var expected = new DateTime(2026, 10, 31, 2, 19, 0, DateTimeKind.Utc);
        Assert.InRange(
            Math.Abs((result.ExpectedExhaustionUtc!.Value - expected).TotalSeconds),
            0,
            1
        );
    }

    [Fact]
    public void Exhaustion_is_data_as_of_when_observed_spend_already_reaches_the_cap()
    {
        var result = CostForecaster.Forecast(
            ForecastTestData.Month(limit: 294m),
            ForecastTestData.Options()
        );

        Assert.Equal(result.DataAsOfUtc, result.ExpectedExhaustionUtc);
    }

    [Fact]
    public void Cap_far_above_projection_has_no_exhaustion_before_period_end()
    {
        var result = CostForecaster.Forecast(
            ForecastTestData.Month(limit: 5000m),
            ForecastTestData.Options()
        );

        Assert.Equal(CostForecastStatus.Sufficient, result.Status);
        Assert.Null(result.ExpectedExhaustionUtc);
    }

    [Fact]
    public void Weekday_pattern_is_projected_per_weekday_not_as_a_flat_mean()
    {
        static decimal Pattern(DateTime day) =>
            day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 2m : 10m;
        var input = ForecastTestData.Month(Pattern, limit: 5000m);

        var result = CostForecaster.Forecast(input, ForecastTestData.Options());

        // Còn lại: phần hôm nay (thứ Sáu = 10) + thứ Bảy 10-31 (= 2).
        var fraction = 725m / 1440m;
        var expected = result.ObservedKnownUsd + 10m * fraction + 2m;
        Assert.Equal(expected, result.ExpectedUsd!.Value, 5);
        Assert.Equal(10m, result.DailyBurnUsd);
        Assert.Equal(0, result.ClippedDays);
    }

    [Fact]
    public void One_off_spike_stays_in_observed_but_is_clipped_from_the_baseline()
    {
        var spikeDay = new DateTime(2026, 10, 6, 0, 0, 0, DateTimeKind.Utc);
        var input = ForecastTestData.Month(day => day == spikeDay ? 100m : 10m, limit: 5000m);

        var result = CostForecaster.Forecast(input, ForecastTestData.Options());

        Assert.Equal(1, result.ClippedDays);
        Assert.Equal(10m, result.DailyBurnUsd);
        Assert.Equal(384m, result.ObservedKnownUsd);
        Assert.Equal(
            result.ObservedKnownUsd + 10m * (725m / 1440m) + 10m,
            result.ExpectedUsd!.Value,
            5
        );
    }

    [Fact]
    public void Zero_baseline_projects_zero_rate_and_never_divides_by_zero()
    {
        var input = ForecastTestData.Month(_ => 0m, limit: 50m, todayCost: 0m);
        var priced = input with
        {
            Days = input.Days.Select(d => d with { Runs = 1, PricedRuns = 1 }).ToList(),
        };

        var result = CostForecaster.Forecast(priced, ForecastTestData.Options());

        Assert.Equal(CostForecastStatus.Sufficient, result.Status);
        Assert.Equal(0m, result.ExpectedUsd);
        Assert.Equal(0m, result.DailyBurnUsd);
        Assert.Null(result.ExpectedExhaustionUtc);
    }

    [Fact]
    public void Exactly_midnight_partial_marker_is_a_valid_empty_range_not_a_closed_day()
    {
        var midnight = new DateTime(2026, 10, 30, 0, 0, 0, DateTimeKind.Utc);
        var input = ForecastTestData.Month(now: midnight, limit: 5000m);
        var open = input.Days.Single(d => d.DayUtc == midnight) with
        {
            ReadThroughUtc = midnight,
            CompletedUtc = midnight,
            Runs = 0,
            PricedRuns = 0,
            CostUsd = 0m,
        };
        input = input with
        {
            Days = input.Days.Where(d => d.DayUtc != midnight).Append(open).ToList(),
        };

        var result = CostForecaster.Forecast(input, ForecastTestData.Options());

        Assert.Equal(CostForecastStatus.Sufficient, result.Status);
        Assert.Equal(midnight, result.DataAsOfUtc);
        Assert.Equal(290m, result.ObservedKnownUsd);
    }

    [Fact]
    public void Day_scope_projects_only_the_open_day()
    {
        var input = ForecastTestData.Month(limit: 20m) with
        {
            Scope = BudgetScope.Day,
            ScopeKey = "2026-10-30",
            PeriodStartUtc = Today,
            PeriodEndUtc = Today.AddDays(1),
        };

        var result = CostForecaster.Forecast(input, ForecastTestData.Options());

        Assert.Equal(CostForecastStatus.Sufficient, result.Status);
        Assert.Equal(4m, result.ObservedKnownUsd);
        Assert.Equal(4m + 10m * (725m / 1440m), result.ExpectedUsd!.Value, 5);
    }

    [Fact]
    public void Forecast_is_deterministic_and_independent_of_input_row_order()
    {
        var input = ForecastTestData.Month(day => 5m + day.Day % 4);
        var shuffled = input with { Days = input.Days.Reverse().ToList() };

        var first = CostForecaster.Forecast(input, ForecastTestData.Options());
        var second = CostForecaster.Forecast(shuffled, ForecastTestData.Options());

        Assert.Equal(first.LowUsd, second.LowUsd);
        Assert.Equal(first.ExpectedUsd, second.ExpectedUsd);
        Assert.Equal(first.HighUsd, second.HighUsd);
        Assert.Equal(first.ExpectedExhaustionUtc, second.ExpectedExhaustionUtc);
        Assert.Equal(first.ClippedDays, second.ClippedDays);
    }

    [Fact]
    public void Missing_marker_returns_insufficient_with_observed_numbers_but_no_forecast()
    {
        var input = ForecastTestData.Month();
        input = input with
        {
            Days = input.Days.Where(d => d.DayUtc != Today.AddDays(-10)).ToList(),
        };

        var result = CostForecaster.Forecast(input, ForecastTestData.Options());

        Assert.True(result.InsufficientData);
        Assert.Contains(CostForecastReasons.CoverageMissing, result.Reasons);
        Assert.Contains(CostForecastReasons.InsufficientDays, result.Reasons);
        Assert.Null(result.LowUsd);
        Assert.Null(result.ExpectedUsd);
        Assert.Null(result.HighUsd);
        Assert.Null(result.DailyBurnUsd);
        Assert.Null(result.ExpectedExhaustionUtc);
        Assert.True(result.ObservedKnownUsd > 0);
    }

    [Fact]
    public void Stale_or_partial_or_invalid_markers_are_distinct_fixed_reasons()
    {
        var input = ForecastTestData.Month();
        var stale = ForecastTestData.Edit(
            input,
            Today.AddDays(-3),
            d => d with { CompletedUtc = ForecastTestData.Now.AddHours(-49) }
        );
        var partial = ForecastTestData.Edit(
            input,
            Today.AddDays(-4),
            d => d with { Coverage = CostForecastCoverageState.Partial }
        );
        var invalid = ForecastTestData.Edit(
            input,
            Today.AddDays(-5),
            d => d with { Coverage = CostForecastCoverageState.Invalid }
        );
        var currentStale = ForecastTestData.Edit(
            input,
            Today,
            d => d with { ReadThroughUtc = ForecastTestData.Now.AddMinutes(-16) }
        );
        var future = ForecastTestData.Edit(
            input,
            Today,
            d => d with { ReadThroughUtc = ForecastTestData.Now.AddMinutes(1) }
        );

        Assert.Contains(CostForecastReasons.CoverageStale, Reasons(stale));
        Assert.Contains(CostForecastReasons.CoverageIncomplete, Reasons(partial));
        Assert.Contains(CostForecastReasons.InvalidCoverage, Reasons(invalid));
        Assert.Contains(CostForecastReasons.CoverageStale, Reasons(currentStale));
        Assert.Contains(CostForecastReasons.InvalidCoverage, Reasons(future));
    }

    [Fact]
    public void Too_few_priced_runs_in_the_baseline_is_insufficient_runs()
    {
        var input = ForecastTestData.Month();
        input = input with
        {
            Days = input
                .Days.Select(d => d with { Runs = 0, PricedRuns = 0, CostUsd = 0m })
                .ToList(),
        };

        var reasons = Reasons(input);

        Assert.Contains(CostForecastReasons.InsufficientRuns, reasons);
    }

    [Fact]
    public void Unpriced_runs_block_every_number_and_report_the_ratio()
    {
        var input = ForecastTestData.Edit(
            ForecastTestData.Month(),
            Today.AddDays(-2),
            d => d with { Runs = 4, PricedRuns = 2 }
        );

        var result = CostForecaster.Forecast(input, ForecastTestData.Options());

        Assert.True(result.InsufficientData);
        Assert.Contains(CostForecastReasons.UnpricedRuns, result.Reasons);
        Assert.NotNull(result.UnpricedRatio);
        Assert.True(result.UnpricedRatio > 0);
        Assert.Null(result.ExpectedUsd);
    }

    [Fact]
    public void Unknown_trigger_source_is_never_classified_as_demand()
    {
        var input = ForecastTestData.Edit(
            ForecastTestData.Month(),
            Today.AddDays(-2),
            d => d with { UnknownRuns = 1 }
        );

        Assert.Contains(CostForecastReasons.TriggerCoverageIncomplete, Reasons(input));
    }

    [Fact]
    public void Scheduled_activity_has_no_fixed_estimate_so_it_never_uses_budget_caps_as_money()
    {
        var withRuns = ForecastTestData.Edit(
            ForecastTestData.Month(),
            Today.AddDays(-2),
            d => d with { ScheduleRuns = 1 }
        );
        var withActiveSchedule = ForecastTestData.Month() with { HasActiveSchedule = true };

        Assert.Contains(CostForecastReasons.ScheduledEstimateUnavailable, Reasons(withRuns));
        Assert.Contains(
            CostForecastReasons.ScheduledEstimateUnavailable,
            Reasons(withActiveSchedule)
        );
    }

    [Fact]
    public void Source_limit_and_invalid_source_rows_are_reported_not_truncated_silently()
    {
        var limited = ForecastTestData.Month() with { SourceLimitExceeded = true };
        var negative = ForecastTestData.Edit(
            ForecastTestData.Month(),
            Today.AddDays(-2),
            d => d with { CostUsd = -1m }
        );
        var duplicate = ForecastTestData.Month();
        duplicate = duplicate with { Days = duplicate.Days.Append(duplicate.Days[0]).ToList() };

        Assert.Contains(CostForecastReasons.SourceLimit, Reasons(limited));
        Assert.Contains(CostForecastReasons.InvalidSource, Reasons(negative));
        Assert.Contains(CostForecastReasons.InvalidSource, Reasons(duplicate));
    }

    [Fact]
    public void Reasons_follow_a_fixed_order_validation_then_coverage_then_samples()
    {
        var input = ForecastTestData.Month() with
        {
            SourceLimitExceeded = true,
            HasActiveSchedule = true,
        };
        input = input with { Days = [] };

        var reasons = Reasons(input);

        Assert.Equal(CostForecastReasons.SourceLimit, reasons[0]);
        Assert.True(
            reasons.ToList().IndexOf(CostForecastReasons.CoverageMissing)
                < reasons.ToList().IndexOf(CostForecastReasons.InsufficientDays)
        );
        Assert.Equal(reasons.Count, reasons.Distinct().Count());
        Assert.True(reasons.Count <= CostForecastReasons.MaxReasons);
    }

    [Theory]
    [InlineData(null, CostForecastReasons.UnlimitedUsd)]
    [InlineData(0, CostForecastReasons.NonPositiveCap)]
    public void Unlimited_and_non_positive_caps_are_skipped(int? cap, string reason)
    {
        var limit = cap is null ? (decimal?)null : cap.Value;

        var result = CostForecaster.Forecast(
            ForecastTestData.Month(limit: limit),
            ForecastTestData.Options()
        );

        Assert.Equal(CostForecastStatus.Skipped, result.Status);
        Assert.Equal(reason, Assert.Single(result.Reasons));
    }

    [Theory]
    [InlineData(BudgetScope.Plan)]
    [InlineData(BudgetScope.ScheduleMonth)]
    [InlineData(BudgetScope.Request)]
    public void Unsupported_scopes_are_skipped_not_insufficient(BudgetScope scope)
    {
        var result = CostForecaster.Forecast(
            ForecastTestData.Month() with
            {
                Scope = scope,
            },
            ForecastTestData.Options()
        );

        Assert.Equal(CostForecastStatus.Skipped, result.Status);
        Assert.Equal(CostForecastReasons.UnsupportedScope, Assert.Single(result.Reasons));
    }

    [Fact]
    public void Closed_or_noncanonical_periods_are_skipped()
    {
        var closed = ForecastTestData.Month() with { NowUtc = ForecastTestData.MonthEnd };
        var wrongKey = ForecastTestData.Month() with { ScopeKey = "2026-9" };
        var wrongEnd = ForecastTestData.Month() with
        {
            PeriodEndUtc = ForecastTestData.MonthEnd.AddDays(1),
        };

        foreach (var input in new[] { closed, wrongKey, wrongEnd })
            Assert.Equal(
                CostForecastReasons.ClosedOrInvalidPeriod,
                Assert.Single(CostForecaster.Forecast(input, ForecastTestData.Options()).Reasons)
            );
    }

    [Fact]
    public void Aggregate_overflow_is_a_fixed_insufficient_reason()
    {
        var input = ForecastTestData.Month(limit: 5000m);
        input = input with
        {
            Days = input
                .Days.Select(d => d with { Runs = int.MaxValue, PricedRuns = int.MaxValue })
                .ToList(),
        };

        var result = CostForecaster.Forecast(input, ForecastTestData.Options());

        Assert.True(result.InsufficientData);
        Assert.Contains(CostForecastReasons.AggregateOverflow, result.Reasons);
    }

    [Fact]
    public void Options_validate_bounds_and_disabled_defaults_do_not_fail()
    {
        Assert.Empty(new CostForecastOptions { IntervalSeconds = 0 }.Validate());
        Assert.NotEmpty(new CostForecastOptions { Enabled = true, IntervalSeconds = 0 }.Validate());
        Assert.NotEmpty(
            new CostForecastOptions { MaxRollupRows = 2_000_000 }.Validate(force: true)
        );
        Assert.NotEmpty(new CostForecastOptions { AlertEvidence = "p95" }.Validate(force: true));
        Assert.NotEmpty(
            new CostForecastOptions { AlertThresholdPercent = 101 }.Validate(force: true)
        );
        Assert.Empty(new CostForecastOptions().Validate(force: true));
    }

    private static IReadOnlyList<string> Reasons(CostForecastInput input) =>
        CostForecaster.Forecast(input, ForecastTestData.Options()).Reasons;
}
