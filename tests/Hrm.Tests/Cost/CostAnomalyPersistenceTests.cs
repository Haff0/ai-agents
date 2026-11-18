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

internal static class AnomalyPersistenceData
{
    internal sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(AnomalyTestData.Now);
    }

    internal static EfCostAnomalyService Create(
        AppDbContext db,
        ITenantContext tenant,
        CostAnomalyOptions? options = null,
        bool allowInMemory = true
    )
    {
        var session = new CostAnomalyTenantSession(db, tenant);
        var runtime = new CostAnomalyRuntime(options ?? new(), new FixedClock(), allowInMemory);
        return new(
            session,
            runtime,
            new CostAnomalySnapshotReader(session, runtime),
            NullLogger<EfCostAnomalyService>.Instance
        );
    }

    internal static async Task<Project> SeedProjectAsync(AppDbContext db, Guid tenantId)
    {
        db.Tenants.Add(Tenant.Create(tenantId, "anomaly test"));
        var project = Project.Create(Guid.NewGuid(), tenantId, "anomaly test");
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project;
    }

    /// <summary>Marker 14 ngày nền + hôm nay, rollup giờ api: nền 2 USD, giờ vừa đóng = currentCost.</summary>
    internal static async Task SeedRollupsAsync(
        AppDbContext db,
        Project project,
        decimal currentCost
    )
    {
        var rows = new List<AnomalyHourlyRow>();
        for (var back = 1; back <= CostAnomalyOptions.BaselineDays; back++)
            rows.Add(AnomalyTestData.Row(AnomalyTestData.Hour.AddDays(-back), "api", 2m));
        rows.Add(AnomalyTestData.Row(AnomalyTestData.Hour, "api", currentCost));
        foreach (var row in rows)
            db.CostRollups.Add(ToRollup(project, row));
        foreach (var day in AnomalyTestData.Days(rows))
            db.CostRollupCoverages.Add(ToMarker(project.TenantId, day));
        await db.SaveChangesAsync();
    }

    private static CostRollup ToRollup(Project project, AnomalyHourlyRow row) =>
        CostRollup.Create(
            new(
                project.TenantId,
                project.Id,
                row.HourUtc,
                CostRollupGranularities.Hour,
                row.TriggerSource,
                row.Model,
                row.Tier,
                row.Cli
            ),
            row.Runs,
            row.PricedRuns,
            row.CostUsd,
            0,
            null,
            0,
            null
        );

    private static CostRollupCoverage ToMarker(Guid tenantId, CostForecastDay day) =>
        CostRollupCoverage.Create(
            new(
                tenantId,
                day.DayUtc,
                day.ReadThroughUtc!.Value,
                day.CompletedUtc!.Value,
                day.Runs,
                day.PricedRuns
            )
        );

    internal static async Task<Guid> SeedRetryLoopAsync(AppDbContext db, Project project, int runs)
    {
        var work = new WorkRequest(
            Guid.NewGuid(),
            project.TenantId,
            project.Id,
            "anomaly test",
            "d",
            null,
            null,
            null
        );
        db.WorkRequests.Add(work);
        for (var i = 0; i < runs; i++)
        {
            var run = AgentRun.Start(work.Id, "cli", "m", "T2", tenantId: project.TenantId);
            run.RecordUsage(null, null, 0.1m, "cli");
            db.AgentRuns.Add(run);
            db.Entry(run).Property(x => x.StartedUtc).CurrentValue = AnomalyTestData.Now.AddMinutes(
                -10
            );
        }
        await db.SaveChangesAsync();
        return work.Id;
    }
}

/// <summary>InMemory explicit không thay thế RepeatableRead, advisory lock, unique constraint hay RLS PostgreSQL.</summary>
public sealed class CostAnomalyPersistenceTests
{
    [Fact]
    public async Task Rollup_spike_stages_one_alert_and_one_audit_and_replay_adds_nothing()
    {
        var (db, tenant, project) = await ArrangeAsync();
        await AnomalyPersistenceData.SeedRollupsAsync(db, project, 10m);
        var service = AnomalyPersistenceData.Create(db, tenant);

        var first = await service.EvaluateProjectAsync(project.TenantId, project.Id, default);
        var second = await service.EvaluateProjectAsync(project.TenantId, project.Id, default);

        Assert.Equal(CostAnomalyEvaluationStatus.Created, first.Status);
        Assert.Equal(1, first.AlertsCreated);
        Assert.Equal(CostAnomalyEvaluationStatus.NoChange, second.Status);
        var alert = await db.CostAnomalyAlerts.SingleAsync();
        Assert.Equal(CostAnomalyRules.SourceSpend, alert.Rule);
        Assert.Equal("api", alert.SubjectKey);
        Assert.Equal(AnomalyTestData.Hour, alert.WindowStartUtc);
        Assert.Equal(10m, alert.ObservedValue);
        Assert.Equal(CostAnomalyOptions.AlgorithmVersion, alert.AlgorithmVersion);
        var audit = await db.AuditEntries.SingleAsync();
        Assert.Equal("cost.anomaly.detected", audit.Action);
        Assert.Equal("CostAnomalyAlert", audit.TargetType);
    }

    [Fact]
    public async Task Normal_hour_creates_nothing()
    {
        var (db, tenant, project) = await ArrangeAsync();
        await AnomalyPersistenceData.SeedRollupsAsync(db, project, 2m);
        var service = AnomalyPersistenceData.Create(db, tenant);

        var result = await service.EvaluateProjectAsync(project.TenantId, project.Id, default);

        Assert.Equal(CostAnomalyEvaluationStatus.NoChange, result.Status);
        Assert.Empty(await db.CostAnomalyAlerts.ToListAsync());
        Assert.Empty(await db.AuditEntries.ToListAsync());
    }

    [Fact]
    public async Task Missing_markers_skip_rollup_rules_and_report_why_without_alerts()
    {
        var (db, tenant, project) = await ArrangeAsync();
        await AnomalyPersistenceData.SeedRollupsAsync(db, project, 10m);
        db.CostRollupCoverages.RemoveRange(await db.CostRollupCoverages.ToListAsync());
        await db.SaveChangesAsync();
        var service = AnomalyPersistenceData.Create(db, tenant);

        var detected = await service.DetectAsync(
            project.TenantId,
            project.Id,
            AnomalyTestData.Now,
            default
        );
        var evaluated = await service.EvaluateProjectAsync(project.TenantId, project.Id, default);

        Assert.Empty(detected.Findings);
        Assert.Contains(CostForecastReasons.CoverageMissing, detected.SkippedReasons);
        Assert.Equal(CostAnomalyEvaluationStatus.NoChange, evaluated.Status);
        Assert.Empty(await db.CostAnomalyAlerts.ToListAsync());
    }

    [Fact]
    public async Task Retry_loop_reads_agent_runs_directly_and_alerts_without_rollup_markers()
    {
        var (db, tenant, project) = await ArrangeAsync();
        var workRequest = await AnomalyPersistenceData.SeedRetryLoopAsync(db, project, 10);
        var service = AnomalyPersistenceData.Create(db, tenant);

        var result = await service.EvaluateProjectAsync(project.TenantId, project.Id, default);

        Assert.Equal(CostAnomalyEvaluationStatus.Created, result.Status);
        var alert = await db.CostAnomalyAlerts.SingleAsync();
        Assert.Equal(CostAnomalyRules.RetryLoop, alert.Rule);
        Assert.Equal(workRequest.ToString("D"), alert.SubjectKey);
        Assert.Equal(10m, alert.ObservedValue);
        Assert.DoesNotContain("prompt", alert.ExplainJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unknown_project_tenant_mismatch_production_storage_and_system_scope_are_rejected()
    {
        var (db, tenant, project) = await ArrangeAsync();
        var service = AnomalyPersistenceData.Create(db, tenant);

        var unknown = await service.EvaluateProjectAsync(project.TenantId, Guid.NewGuid(), default);

        Assert.Equal(CostAnomalyEvaluationStatus.Skipped, unknown.Status);
        Assert.Equal(CostAnomalyReasons.ProjectNotFound, unknown.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.EvaluateProjectAsync(Guid.NewGuid(), project.Id, default)
        );
        var production = AnomalyPersistenceData.Create(db, tenant, allowInMemory: false);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            production.EvaluateProjectAsync(project.TenantId, project.Id, default)
        );
        tenant.SetSystem();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.EvaluateProjectAsync(project.TenantId, project.Id, default)
        );
    }

    [Fact]
    public async Task Project_page_is_tenant_scoped_stable_and_bounded()
    {
        var (db, tenant, project) = await ArrangeAsync();
        db.Projects.Add(Project.Create(Guid.NewGuid(), project.TenantId, "second"));
        await db.SaveChangesAsync();
        var service = AnomalyPersistenceData.Create(
            db,
            tenant,
            new() { MaxProjectsPerTenantBatch = 1 }
        );

        var first = await service.ReadProjectPageAsync(project.TenantId, null, 1, default);
        var second = await service.ReadProjectPageAsync(
            project.TenantId,
            first.LastBudgetId,
            1,
            default
        );

        Assert.True(first.HasMore);
        Assert.False(second.HasMore);
        Assert.Equal(2, first.BudgetIds.Concat(second.BudgetIds).Distinct().Count());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.ReadProjectPageAsync(project.TenantId, null, 2, default)
        );
    }

    [Fact]
    public void Alert_factory_validates_and_dedupe_ignores_measured_values_and_sensitivity()
    {
        var snapshot = Snapshot();
        var same = snapshot with
        {
            ObservedValue = 99m,
            BaselineValue = 1m,
            Ratio = 99m,
            Sensitivity = "High",
            Severity = CostAnomalySeverities.Critical,
        };
        var otherWindow = snapshot with { WindowStartUtc = snapshot.WindowStartUtc.AddHours(1) };
        var now = AnomalyTestData.Now;

        Assert.Equal(
            CostAnomalyAlert.Create(snapshot, now).Id,
            CostAnomalyAlert.Create(same, now).Id
        );
        Assert.NotEqual(
            CostAnomalyAlert.Create(snapshot, now).Id,
            CostAnomalyAlert.Create(otherWindow, now).Id
        );
        Assert.Throws<ArgumentException>(() =>
            CostAnomalyAlert.Create(snapshot with { Rule = "made_up" }, now)
        );
        Assert.Throws<ArgumentException>(() =>
            CostAnomalyAlert.Create(snapshot with { ObservedValue = -1m }, now)
        );
        Assert.Throws<ArgumentException>(() =>
            CostAnomalyAlert.Create(snapshot with { Ratio = 1.0000001m }, now)
        );
        Assert.Throws<ArgumentException>(() =>
            CostAnomalyAlert.Create(snapshot with { ExplainJson = new string('x', 2001) }, now)
        );
    }

    private static CostAnomalyAlertSnapshot Snapshot() =>
        new()
        {
            TenantId = AnomalyTestData.Tenant,
            ProjectId = AnomalyTestData.Project,
            Rule = CostAnomalyRules.SourceSpend,
            SubjectKey = "api",
            WindowStartUtc = AnomalyTestData.Hour,
            Severity = CostAnomalySeverities.Warning,
            ObservedValue = 10m,
            BaselineValue = 2m,
            Ratio = 5m,
            Sensitivity = "Medium",
            AlgorithmVersion = CostAnomalyOptions.AlgorithmVersion,
            ExplainJson = "{}",
        };

    private static async Task<(
        AppDbContext Db,
        AmbientTenantContext Tenant,
        Project Project
    )> ArrangeAsync()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        var db = ThresholdTestData.NewDb(tenant);
        return (db, tenant, await AnomalyPersistenceData.SeedProjectAsync(db, id));
    }
}
