using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Cost;

internal static class ForecastPersistenceData
{
    internal static readonly DateTime Now = ForecastTestData.Now;

    internal sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    internal static (EfCostForecastService Service, CostForecastSnapshotReader Reader) Create(
        AppDbContext db,
        ITenantContext tenant,
        CostForecastOptions? options = null,
        bool allowInMemory = true
    )
    {
        var session = new CostForecastTenantSession(db, tenant);
        var runtime = new CostForecastRuntime(options ?? new(), new FixedClock(), allowInMemory);
        var reader = new CostForecastSnapshotReader(session, runtime);
        return (
            new EfCostForecastService(
                session,
                runtime,
                reader,
                NullLogger<EfCostForecastService>.Instance
            ),
            reader
        );
    }

    internal static async Task<Budget> SeedMonthBudgetAsync(
        AppDbContext db,
        Guid tenantId,
        decimal limit
    )
    {
        var projectId = Guid.NewGuid();
        db.Tenants.Add(Tenant.Create(tenantId, "forecast test"));
        db.Projects.Add(Project.Create(projectId, tenantId, "forecast test"));
        var budget = Budget.Create(
            tenantId,
            projectId,
            BudgetScope.Month,
            "2026-10",
            ForecastTestData.MonthStart,
            ForecastTestData.MonthStart,
            ForecastTestData.MonthEnd
        );
        budget.TryReserve(0m, limit, null, Now, TimeSpan.FromMinutes(1));
        db.Budgets.Add(budget);
        await db.SaveChangesAsync();
        return budget;
    }

    /// <summary>Marker + một dòng rollup ngày (2 run, 10 USD) cho 10-01..10-29 và marker mở hôm nay.</summary>
    internal static async Task SeedCoverageAsync(
        AppDbContext db,
        Budget budget,
        int skipDayOffset = -1
    )
    {
        for (var offset = 0; offset < 29; offset++)
        {
            var day = ForecastTestData.MonthStart.AddDays(offset);
            db.CostRollupCoverages.Add(Marker(budget.TenantId, day, day.AddDays(1), 2));
            db.CostRollups.Add(Row(budget, day, 10m));
        }
        var today = Now.Date;
        db.CostRollupCoverages.Add(Marker(budget.TenantId, today, Now.AddMinutes(-5), 1));
        db.CostRollups.Add(Row(budget, today, 4m, runs: 1));
        await db.SaveChangesAsync();
        if (skipDayOffset >= 0)
        {
            var missing = ForecastTestData.MonthStart.AddDays(skipDayOffset);
            db.CostRollupCoverages.RemoveRange(
                await db.CostRollupCoverages.Where(x => x.DayUtc == missing).ToListAsync()
            );
            await db.SaveChangesAsync();
        }
    }

    private static CostRollupCoverage Marker(
        Guid tenantId,
        DateTime day,
        DateTime readThrough,
        int runs
    )
    {
        // Ngày đóng hoàn tất 1 giờ trước; marker mở hoàn tất đúng mốc đã đọc.
        var completed = readThrough <= Now.Date ? Now.AddHours(-1) : readThrough;
        return CostRollupCoverage.Create(new(tenantId, day, readThrough, completed, runs, runs));
    }

    private static CostRollup Row(Budget budget, DateTime day, decimal cost, int runs = 2) =>
        CostRollup.Create(
            new(
                budget.TenantId,
                budget.ProjectId,
                day,
                CostRollupGranularities.Day,
                RunTriggerSources.Api,
                "model",
                "T2",
                "cli"
            ),
            runs,
            runs,
            cost,
            0,
            null,
            0,
            null
        );
}

/// <summary>InMemory explicit không thay thế RepeatableRead, advisory lock, unique constraint hay RLS PostgreSQL.</summary>
public sealed class CostForecastPersistenceTests
{
    [Fact]
    public async Task Projected_overrun_stages_one_alert_and_one_audit_and_replay_does_not_duplicate()
    {
        var (db, tenant, budget) = await ArrangeAsync(300m);
        var (service, _) = ForecastPersistenceData.Create(db, tenant);

        var first = await service.EvaluateBudgetAsync(tenant.TenantId!.Value, budget.Id, default);
        var second = await service.EvaluateBudgetAsync(tenant.TenantId!.Value, budget.Id, default);

        Assert.Equal(CostForecastEvaluationStatus.Created, first.Status);
        Assert.Equal(CostForecastEvaluationStatus.NoChange, second.Status);
        var alert = await db.CostForecastAlerts.SingleAsync();
        Assert.Equal(309.034722m, alert.LowUsd);
        Assert.Equal(309.034722m, alert.ExpectedUsd, 6);
        Assert.Equal(CostForecastEvidence.LowerScenario, alert.Evidence);
        Assert.Equal(100, alert.ThresholdPercent);
        Assert.Equal(budget.Id, alert.BudgetId);
        var audit = await db.AuditEntries.SingleAsync();
        Assert.Equal("cost.forecast.projected", audit.Action);
        Assert.Equal("CostForecastAlert", audit.TargetType);
        await AssertBudgetUntouchedAsync(db, budget);
    }

    [Fact]
    public async Task Equality_with_the_threshold_is_not_an_alert_and_expected_evidence_is_more_sensitive()
    {
        var (db, tenant, budget) = await ArrangeAsync(309.034722m);
        var (lower, _) = ForecastPersistenceData.Create(db, tenant);

        var atThreshold = await lower.EvaluateBudgetAsync(
            tenant.TenantId!.Value,
            budget.Id,
            default
        );

        Assert.Equal(CostForecastEvaluationStatus.NoChange, atThreshold.Status);
        Assert.Empty(await db.CostForecastAlerts.ToListAsync());
        var (expected, _) = ForecastPersistenceData.Create(
            db,
            tenant,
            new()
            {
                AlertEvidence = CostForecastEvidence.ExpectedScenario,
                AlertThresholdPercent = 99,
            }
        );
        var sensitive = await expected.EvaluateBudgetAsync(
            tenant.TenantId!.Value,
            budget.Id,
            default
        );
        Assert.Equal(CostForecastEvaluationStatus.Created, sensitive.Status);
        Assert.Equal(99, (await db.CostForecastAlerts.SingleAsync()).ThresholdPercent);
    }

    [Fact]
    public async Task Disabled_project_policy_overrides_tenant_default_and_blocks_alerts()
    {
        var (db, tenant, budget) = await ArrangeAsync(300m);
        db.CostPolicies.Add(
            CostPolicy.Create(
                new(budget.TenantId, null, [80, 100], Enabled: true),
                ForecastPersistenceData.Now
            )
        );
        db.CostPolicies.Add(
            CostPolicy.Create(
                new(budget.TenantId, budget.ProjectId, [80, 100], Enabled: false),
                ForecastPersistenceData.Now
            )
        );
        await db.SaveChangesAsync();
        var (service, _) = ForecastPersistenceData.Create(db, tenant);

        var result = await service.EvaluateBudgetAsync(tenant.TenantId!.Value, budget.Id, default);

        Assert.Equal(CostForecastEvaluationStatus.Skipped, result.Status);
        Assert.Equal(CostForecastReasons.PolicyDisabled, result.Reason);
        Assert.Empty(await db.CostForecastAlerts.ToListAsync());
    }

    [Fact]
    public async Task Missing_marker_returns_insufficient_data_without_alert_or_audit()
    {
        var (db, tenant, budget) = await ArrangeAsync(300m, skipDayOffset: 9);
        var (service, _) = ForecastPersistenceData.Create(db, tenant);

        var evaluated = await service.EvaluateBudgetAsync(
            tenant.TenantId!.Value,
            budget.Id,
            default
        );
        var forecast = await service.ForecastAsync(
            new(tenant.TenantId!.Value, budget.Id, ForecastPersistenceData.Now),
            default
        );

        Assert.Equal(CostForecastEvaluationStatus.InsufficientData, evaluated.Status);
        Assert.Equal(CostForecastReasons.CoverageMissing, evaluated.Reason);
        Assert.True(forecast.InsufficientData);
        Assert.Null(forecast.ExpectedUsd);
        Assert.Empty(await db.CostForecastAlerts.ToListAsync());
        Assert.Empty(await db.AuditEntries.ToListAsync());
    }

    [Fact]
    public async Task Rollup_rows_without_a_marker_are_not_treated_as_covered_and_empty_marked_days_are_zero()
    {
        var (db, tenant, budget) = await ArrangeAsync(300m, skipDayOffset: 3);
        var emptyDay = ForecastTestData.MonthStart.AddDays(4);
        db.CostRollups.RemoveRange(
            await db.CostRollups.Where(x => x.BucketStartUtc == emptyDay).ToListAsync()
        );
        await db.SaveChangesAsync();
        var (_, reader) = ForecastPersistenceData.Create(db, tenant);

        var snapshot = await reader.ReadAsync(
            new(tenant.TenantId!.Value, budget.Id, ForecastPersistenceData.Now),
            default
        );

        var days = snapshot!.Input.Days;
        Assert.DoesNotContain(days, d => d.DayUtc == ForecastTestData.MonthStart.AddDays(3));
        var empty = Assert.Single(days, d => d.DayUtc == emptyDay);
        Assert.Equal(CostForecastCoverageState.Complete, empty.Coverage);
        Assert.Equal(0, empty.Runs);
        Assert.Equal(0m, empty.CostUsd);
        var today = Assert.Single(days, d => d.DayUtc == ForecastPersistenceData.Now.Date);
        Assert.Equal(CostForecastCoverageState.Partial, today.Coverage);
    }

    [Fact]
    public async Task Forecast_is_scoped_to_the_tenant_and_reports_unknown_budgets_without_data()
    {
        var (db, tenant, budget) = await ArrangeAsync(300m);
        var (service, _) = ForecastPersistenceData.Create(db, tenant);

        var unknown = await service.ForecastAsync(
            new(tenant.TenantId!.Value, Guid.NewGuid(), ForecastPersistenceData.Now),
            default
        );

        Assert.Equal(CostForecastStatus.Skipped, unknown.Status);
        Assert.Equal(CostForecastReasons.BudgetNotFound, Assert.Single(unknown.Reasons));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ForecastAsync(
                new(Guid.NewGuid(), budget.Id, ForecastPersistenceData.Now),
                default
            )
        );
    }

    [Fact]
    public async Task Production_storage_and_system_tenant_are_rejected_before_any_read()
    {
        var (db, tenant, budget) = await ArrangeAsync(300m);
        var (production, _) = ForecastPersistenceData.Create(db, tenant, allowInMemory: false);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            production.EvaluateBudgetAsync(tenant.TenantId!.Value, budget.Id, default)
        );
        var (service, _) = ForecastPersistenceData.Create(db, tenant);
        tenant.SetSystem();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.EvaluateBudgetAsync(budget.TenantId, budget.Id, default)
        );
    }

    [Fact]
    public async Task Budget_page_lists_only_day_and_month_budgets_in_stable_order_with_has_more()
    {
        var (db, tenant, budget) = await ArrangeAsync(300m);
        db.Budgets.Add(
            Budget.Create(
                budget.TenantId,
                budget.ProjectId,
                BudgetScope.Plan,
                "plan-1",
                ForecastPersistenceData.Now
            )
        );
        db.Budgets.Add(
            Budget.Create(
                budget.TenantId,
                budget.ProjectId,
                BudgetScope.Day,
                "2026-10-30",
                ForecastPersistenceData.Now,
                ForecastPersistenceData.Now.Date,
                ForecastPersistenceData.Now.Date.AddDays(1)
            )
        );
        await db.SaveChangesAsync();
        var (service, _) = ForecastPersistenceData.Create(
            db,
            tenant,
            new() { MaxBudgetsPerTenantBatch = 1 }
        );

        var first = await service.ReadBudgetPageAsync(budget.TenantId, null, 1, default);
        var second = await service.ReadBudgetPageAsync(
            budget.TenantId,
            first.LastBudgetId,
            1,
            default
        );

        Assert.True(first.HasMore);
        Assert.False(second.HasMore);
        Assert.Equal(2, first.BudgetIds.Concat(second.BudgetIds).Distinct().Count());
        Assert.True(CostThresholdGuidOrder.Compare(first.BudgetIds[0], second.BudgetIds[0]) < 0);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.ReadBudgetPageAsync(budget.TenantId, null, 2, default)
        );
    }

    [Fact]
    public void Forecast_alert_factory_rejects_unquantized_money_and_misordered_scenarios()
    {
        var valid = AlertSnapshot();
        Assert.Equal(
            CostForecastAlert.Create(valid, ForecastPersistenceData.Now).Id,
            CostForecastAlert
                .Create(valid with { LimitUsd = 999m, HighUsd = 400m }, ForecastPersistenceData.Now)
                .Id
        );
        Assert.Throws<ArgumentException>(() =>
            CostForecastAlert.Create(
                valid with
                {
                    LowUsd = 300.0000001m,
                },
                ForecastPersistenceData.Now
            )
        );
        Assert.Throws<ArgumentException>(() =>
            CostForecastAlert.Create(valid with { LowUsd = 320m }, ForecastPersistenceData.Now)
        );
        Assert.Throws<ArgumentException>(() =>
            CostForecastAlert.Create(
                valid with
                {
                    Scope = BudgetScope.Plan,
                },
                ForecastPersistenceData.Now
            )
        );
        Assert.Throws<ArgumentException>(() =>
            CostForecastAlert.Create(valid with { Evidence = "p95" }, ForecastPersistenceData.Now)
        );
    }

    [Fact]
    public void Forecast_alert_dedupe_namespace_is_distinct_from_threshold_alerts()
    {
        var forecast = CostForecastAlert.Create(AlertSnapshot(), ForecastPersistenceData.Now);
        var threshold = CostAlert.Create(
            new()
            {
                TenantId = forecast.TenantId,
                ProjectId = forecast.ProjectId,
                BudgetId = forecast.BudgetId,
                Scope = forecast.Scope,
                ScopeKey = forecast.ScopeKey,
                PeriodStartUtc = forecast.PeriodStartUtc,
                PeriodEndUtc = forecast.PeriodEndUtc,
                ThresholdPercent = forecast.ThresholdPercent,
                LimitUsd = 100m,
            },
            ForecastPersistenceData.Now
        );

        Assert.NotEqual(threshold.Id, forecast.Id);
        Assert.NotEqual(threshold.Fingerprint, forecast.Fingerprint);
    }

    private static CostForecastAlertSnapshot AlertSnapshot() =>
        new()
        {
            TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            ProjectId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            BudgetId = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Scope = BudgetScope.Month,
            ScopeKey = "2026-10",
            PeriodStartUtc = ForecastTestData.MonthStart,
            PeriodEndUtc = ForecastTestData.MonthEnd,
            ThresholdPercent = 100,
            LimitUsd = 300m,
            ObservedKnownUsd = 294m,
            LowUsd = 305m,
            ExpectedUsd = 309m,
            HighUsd = 310m,
            DataAsOfUtc = ForecastPersistenceData.Now,
            Evidence = CostForecastEvidence.LowerScenario,
            AlgorithmVersion = CostForecastOptions.AlgorithmVersion,
        };

    private static async Task<(
        AppDbContext Db,
        AmbientTenantContext Tenant,
        Budget Budget
    )> ArrangeAsync(decimal limit, int skipDayOffset = -1)
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        var db = ThresholdTestData.NewDb(tenant);
        var budget = await ForecastPersistenceData.SeedMonthBudgetAsync(db, id, limit);
        await ForecastPersistenceData.SeedCoverageAsync(db, budget, skipDayOffset);
        return (db, tenant, budget);
    }

    private static async Task AssertBudgetUntouchedAsync(AppDbContext db, Budget before)
    {
        var after = await db.Budgets.AsNoTracking().SingleAsync(b => b.Id == before.Id);
        Assert.Equal(before.SpentUsd, after.SpentUsd);
        Assert.Equal(before.ReservedUsd, after.ReservedUsd);
        Assert.Equal(before.Version, after.Version);
    }
}

/// <summary>Marker độ phủ ghi cùng rollup; InMemory chỉ kiểm chứng dữ liệu, không kiểm chứng rollback PostgreSQL.</summary>
public sealed class CostRollupCoverageTests
{
    private static readonly DateTime Day = CostRollupTestData.Day;

    [Fact]
    public async Task Empty_closed_day_gets_a_complete_zero_marker()
    {
        var (db, tenant, id) = Arrange();
        var past = Day.AddDays(-1);

        var result = await NewBuilder(db, tenant).RebuildDayAsync(id, past, default);

        Assert.Equal(CostRollupDayStatus.Completed, result.Status);
        var marker = await db.CostRollupCoverages.SingleAsync();
        Assert.Equal(past, marker.DayUtc);
        Assert.Equal(Day, marker.ReadThroughUtc);
        Assert.True(marker.IsDayClosed);
        Assert.Equal(0, marker.SourceRuns);
        Assert.Empty(await db.CostRollups.ToListAsync());
    }

    [Fact]
    public async Task Open_day_marker_stops_at_the_scan_clock_and_future_timestamps_are_excluded()
    {
        var (db, tenant, id) = Arrange();
        var runs = await CostRollupTestData.SeedAsync(db, id, Guid.NewGuid(), 1m, 2m);
        var late = await db.AgentRuns.SingleAsync(x => x.Id == runs[1]);
        db.Entry(late).Property(x => x.StartedUtc).CurrentValue = Day.AddHours(13);
        await db.SaveChangesAsync();

        var result = await NewBuilder(db, tenant).RebuildDayAsync(id, Day, default);

        Assert.Equal(1, result.SourceRuns);
        var marker = await db.CostRollupCoverages.SingleAsync();
        Assert.Equal(Day.AddHours(12), marker.ReadThroughUtc);
        Assert.False(marker.IsDayClosed);
        Assert.Equal(1, marker.PricedRuns);
    }

    [Fact]
    public async Task Replay_replaces_the_marker_instead_of_duplicating_it()
    {
        var (db, tenant, id) = Arrange();
        await CostRollupTestData.SeedAsync(db, id, Guid.NewGuid(), 1m);
        var builder = NewBuilder(db, tenant);

        await builder.RebuildDayAsync(id, Day, default);
        await builder.RebuildDayAsync(id, Day, default);

        Assert.Equal(1, await db.CostRollupCoverages.CountAsync());
        Assert.Equal(1, (await db.CostRollupCoverages.SingleAsync()).SourceRuns);
    }

    [Fact]
    public async Task Failed_rebuild_keeps_the_previous_marker_and_rows()
    {
        var (db, tenant, id) = Arrange();
        var project = Guid.NewGuid();
        await CostRollupTestData.SeedAsync(db, id, project, 1m);
        var builder = NewBuilder(db, tenant, new() { MaxRunsPerDay = 1 });
        await builder.RebuildDayAsync(id, Day, default);
        await CostRollupTestData.SeedAsync(db, id, project, 1m);

        var failed = await builder.RebuildDayAsync(id, Day, default);

        Assert.Equal(CostRollupDayStatus.Failed, failed.Status);
        Assert.Equal("cost_rollup.source_limit", failed.ErrorCode);
        Assert.Equal(1, (await db.CostRollupCoverages.SingleAsync()).SourceRuns);
        Assert.NotEmpty(await db.CostRollups.ToListAsync());
    }

    [Fact]
    public async Task Cleanup_removes_only_expired_markers_with_the_expired_rollups()
    {
        var (db, tenant, id) = Arrange();
        var old = Day.AddDays(-200);
        db.CostRollupCoverages.Add(
            CostRollupCoverage.Create(new(id, old, old.AddDays(1), Day, 0, 0))
        );
        db.CostRollupCoverages.Add(
            CostRollupCoverage.Create(new(id, Day.AddDays(-1), Day, Day.AddHours(1), 0, 0))
        );
        await db.SaveChangesAsync();

        await NewBuilder(db, tenant).CleanupAsync(id, default);

        var remaining = await db.CostRollupCoverages.SingleAsync();
        Assert.Equal(Day.AddDays(-1), remaining.DayUtc);
    }

    [Fact]
    public void Coverage_factory_enforces_the_read_window_and_counts()
    {
        var id = Guid.NewGuid();
        var midnight = CostRollupCoverage.Create(new(id, Day, Day, Day, 0, 0));
        Assert.False(midnight.IsDayClosed);
        Assert.Throws<ArgumentException>(() =>
            CostRollupCoverage.Create(
                new(id, Day, Day.AddDays(1).AddTicks(1), Day.AddDays(2), 0, 0)
            )
        );
        Assert.Throws<ArgumentException>(() =>
            CostRollupCoverage.Create(new(id, Day, Day.AddHours(5), Day.AddHours(4), 0, 0))
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CostRollupCoverage.Create(new(id, Day, Day.AddHours(5), Day.AddHours(5), 1, 2))
        );
        Assert.Throws<ArgumentException>(() =>
            CostRollupCoverage.Create(
                new(id, Day.AddHours(1), Day.AddHours(2), Day.AddHours(3), 0, 0)
            )
        );
    }

    private static (AppDbContext Db, AmbientTenantContext Tenant, Guid Id) Arrange()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        return (ThresholdTestData.NewDb(tenant), tenant, id);
    }

    private static Hrm.Infrastructure.Cost.RollupBuilder NewBuilder(
        AppDbContext db,
        ITenantContext tenant,
        CostRollupOptions? options = null
    ) =>
        new(
            db,
            tenant,
            Microsoft.Extensions.Options.Options.Create(options ?? new()),
            Microsoft.Extensions.Options.Options.Create(
                new Hrm.Application.Abstractions.Retention.RetentionOptions()
            ),
            new CostRollupTestData.Clock(),
            allowInMemoryForTests: true
        );
}
