using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Cost;

namespace Hrm.Tests.Cost;

public sealed class CostThresholdEvaluatorTests
{
    [Theory]
    [InlineData(79, "")]
    [InlineData(80, "80")]
    [InlineData(81, "80")]
    [InlineData(100, "80,100")]
    [InlineData(120, "80,100")]
    public void Thresholds_observe_each_budget_without_rounding_or_summing_other_scopes(
        int spent,
        string expected
    )
    {
        var snapshot = Snapshot() with { SpentUsd = spent };
        var decision = ThresholdEvaluator.Evaluate(snapshot, [80, 100], Now);
        Assert.Null(decision.SkipReason);
        Assert.Equal(expected, string.Join(',', decision.Thresholds));
    }

    [Fact]
    public void Lease_expiry_uses_same_strict_less_than_boundary_as_budget_without_mutating_snapshot()
    {
        var snapshot = Snapshot() with { SpentUsd = 79m, ReservedUsd = 2m, ReservedUntilUtc = Now };
        Assert.Contains(80, ThresholdEvaluator.Evaluate(snapshot, [80, 100], Now).Thresholds);
        var expired = ThresholdEvaluator.Evaluate(snapshot, [80, 100], Now.AddTicks(1));
        Assert.Empty(expired.Thresholds);
        Assert.Equal(0m, expired.ActiveReservedUsd);
        Assert.Equal(2m, snapshot.ReservedUsd);
        Assert.Contains(
            80,
            ThresholdEvaluator
                .Evaluate(snapshot with { ReservedUntilUtc = null }, [80], Now)
                .Thresholds
        );
    }

    [Theory]
    [InlineData(null, "unlimited_usd")]
    [InlineData(0, "non_positive_cap")]
    public void Unlimited_and_zero_cap_have_no_percentage_division(int? cap, string reason)
    {
        var result = ThresholdEvaluator.Evaluate(
            Snapshot() with
            {
                LimitUsd = cap,
                SpentUsd = 200m,
            },
            [80, 100],
            Now
        );
        Assert.Empty(result.Thresholds);
        Assert.Equal(reason, result.SkipReason);
    }

    [Fact]
    public void Current_canonical_day_month_and_schedule_are_distinct_from_closed_future_or_malformed_periods()
    {
        var current = Snapshot();
        Assert.Null(ThresholdEvaluator.Evaluate(current, [80], Now).SkipReason);
        AssertClosedPeriods(current);
        var month = current with
        {
            Scope = BudgetScope.Month,
            ScopeKey = "2026-10",
            PeriodStartUtc = Day.AddDays(-29),
            PeriodEndUtc = Day.AddDays(2),
        };
        Assert.Null(ThresholdEvaluator.Evaluate(month, [80], Now).SkipReason);
        var schedule = month with
        {
            Scope = BudgetScope.ScheduleMonth,
            ScopeKey = Guid.NewGuid().ToString("N") + "/2026-10",
        };
        Assert.Null(ThresholdEvaluator.Evaluate(schedule, [80], Now).SkipReason);
        Assert.Equal(
            "closed_or_invalid_period",
            ThresholdEvaluator
                .Evaluate(schedule with { ScopeKey = "not-a-schedule/2026-10" }, [80], Now)
                .SkipReason
        );
    }

    [Fact]
    public void Plan_is_opaque_case_preserved_lifetime_and_needs_no_guid_or_synthetic_month()
    {
        var plan = Snapshot() with
        {
            Scope = BudgetScope.Plan,
            ScopeKey = "Release/Plan-A:not-a-guid",
            PeriodStartUtc = null,
            PeriodEndUtc = null,
            SpentUsd = 81m,
        };
        Assert.Contains(
            80,
            ThresholdEvaluator.Evaluate(plan, [80, 100], Now.AddYears(1)).Thresholds
        );
        Assert.Equal(
            "closed_or_invalid_period",
            ThresholdEvaluator.Evaluate(plan with { PeriodStartUtc = Day }, [80], Now).SkipReason
        );
        var first = Alert(plan);
        Assert.Equal(first.Id, Alert(plan with { LimitUsd = 200m }).Id);
        Assert.NotEqual(
            first.Id,
            Alert(plan with { ScopeKey = plan.ScopeKey.ToLowerInvariant() }).Id
        );
    }

    [Fact]
    public void Invalid_source_and_threshold_bounds_never_become_alerts()
    {
        Assert.Equal(
            "invalid_source",
            ThresholdEvaluator
                .Evaluate(Snapshot() with { TenantId = Guid.Empty }, [80], Now)
                .SkipReason
        );
        Assert.Equal(
            "invalid_source",
            ThresholdEvaluator.Evaluate(Snapshot() with { SpentUsd = -1m }, [80], Now).SkipReason
        );
        Assert.Equal(
            "invalid_source",
            ThresholdEvaluator
                .Evaluate(Snapshot() with { SpentUsd = 0.0000001m }, [80], Now)
                .SkipReason
        );
        Assert.Equal(
            "unsupported_scope",
            ThresholdEvaluator
                .Evaluate(Snapshot() with { Scope = BudgetScope.Request }, [80], Now)
                .SkipReason
        );
        Assert.Throws<ArgumentException>(() =>
            ThresholdEvaluator.Evaluate(Snapshot(), [0, 80], Now)
        );
        Assert.Throws<ArgumentException>(() => CostPolicy.Normalize(Enumerable.Range(1, 9)));
        Assert.Equal(new[] { 50, 80, 100 }, CostPolicy.Normalize([100, 80, 50, 80]));
        Assert.Throws<ArgumentException>(() => Alert(Snapshot() with { PeriodEndUtc = null }));
    }

    [Fact]
    public void Options_are_opt_in_and_manual_operations_always_force_bounds()
    {
        var options = new CostThresholdOptions { MaxBudgetsPerTenantBatch = 1001 };
        Assert.Empty(options.Validate());
        Assert.NotEmpty(options.Validate(force: true));
        options.Enabled = true;
        Assert.NotEmpty(options.Validate());
    }

    private static readonly DateTime Day = new(2026, 10, 30, 0, 0, 0, DateTimeKind.Utc);
    private static DateTime Now => Day.AddHours(12);

    private static BudgetThresholdSnapshot Snapshot() =>
        new()
        {
            BudgetId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            ProjectId = Guid.NewGuid(),
            Scope = BudgetScope.Day,
            ScopeKey = "2026-10-30",
            PeriodStartUtc = Day,
            PeriodEndUtc = Day.AddDays(1),
            LimitUsd = 100m,
            SpentUsd = 0m,
            ReservedUsd = 0m,
            ReservedUntilUtc = null,
        };

    private static CostAlert Alert(BudgetThresholdSnapshot s) =>
        CostAlert.Create(
            new CostAlertSnapshot
            {
                TenantId = s.TenantId,
                ProjectId = s.ProjectId,
                BudgetId = s.BudgetId,
                Scope = s.Scope,
                ScopeKey = s.ScopeKey,
                PeriodStartUtc = s.PeriodStartUtc,
                PeriodEndUtc = s.PeriodEndUtc,
                ThresholdPercent = 80,
                LimitUsd = s.LimitUsd!.Value,
                SpentUsd = s.SpentUsd,
                ObservedReservedUsd = s.ReservedUsd,
                ActiveReservedUsd = s.ReservedUsd,
            },
            Now
        );

    private static void AssertClosedPeriods(BudgetThresholdSnapshot current)
    {
        Assert.Equal(
            "closed_or_invalid_period",
            ThresholdEvaluator.Evaluate(current, [80], Day.AddDays(1)).SkipReason
        );
        Assert.Equal(
            "closed_or_invalid_period",
            ThresholdEvaluator.Evaluate(current, [80], Day.AddTicks(-1)).SkipReason
        );
        Assert.Equal(
            "closed_or_invalid_period",
            ThresholdEvaluator.Evaluate(current with { PeriodEndUtc = null }, [80], Now).SkipReason
        );
        Assert.Equal(
            "closed_or_invalid_period",
            ThresholdEvaluator
                .Evaluate(current with { ScopeKey = "2026-10-3" }, [80], Now)
                .SkipReason
        );
    }
}
