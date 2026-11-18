using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Cost;

/// <summary>InMemory explicit: không chứng minh unique index một phanh tripped mỗi nguồn hay RLS PostgreSQL.</summary>
public sealed class CostBrakeTests
{
    private static readonly DateTime Now = AnomalyTestData.Now;

    [Fact]
    public async Task Disabled_by_default_neither_trips_nor_blocks_even_with_a_tripped_row()
    {
        var (db, tenant, project) = await ArrangeAsync();
        await AddAlertAsync(db, project, RunTriggerSources.Schedule);
        db.CostBrakes.Add(Tripped(project, RunTriggerSources.Chat, CostBrakeModes.Enforce));
        await db.SaveChangesAsync();
        var service = Create(db, tenant, new CostBrakeOptions());

        var created = await service.EvaluateProjectAsync(project.TenantId, project.Id, default);
        var blocks = await service.BlocksAsync(
            project.TenantId,
            project.Id,
            RunTriggerSources.Chat,
            default
        );

        Assert.Equal(0, created);
        Assert.False(blocks);
        Assert.Single(await db.CostBrakes.ToListAsync());
        Assert.Empty(await db.AuditEntries.ToListAsync());
    }

    [Fact]
    public async Task Dry_run_records_and_audits_but_never_blocks()
    {
        var (db, tenant, project) = await ArrangeAsync();
        var alert = await AddAlertAsync(db, project, RunTriggerSources.Schedule);
        var service = Create(db, tenant, Enabled());

        var created = await service.EvaluateProjectAsync(project.TenantId, project.Id, default);

        Assert.Equal(1, created);
        var brake = await db.CostBrakes.SingleAsync();
        Assert.Equal(CostBrakeModes.DryRun, brake.Mode);
        Assert.Equal(RunTriggerSources.Schedule, brake.Source);
        Assert.Equal(alert, brake.TriggerAlertId);
        Assert.False(
            await service.BlocksAsync(
                project.TenantId,
                project.Id,
                RunTriggerSources.Schedule,
                default
            )
        );
        var audit = await db.AuditEntries.SingleAsync();
        Assert.Equal("cost.brake.tripped", audit.Action);
    }

    [Fact]
    public async Task Enforce_blocks_only_the_braked_source_of_the_braked_project()
    {
        var (db, tenant, project) = await ArrangeAsync();
        await AddAlertAsync(db, project, RunTriggerSources.Schedule);
        var service = Create(db, tenant, Enabled(CostBrakeConfigModes.Enforce));

        await service.EvaluateProjectAsync(project.TenantId, project.Id, default);

        Assert.True(
            await service.BlocksAsync(
                project.TenantId,
                project.Id,
                RunTriggerSources.Schedule,
                default
            )
        );
        Assert.False(
            await service.BlocksAsync(project.TenantId, project.Id, RunTriggerSources.Chat, default)
        );
        Assert.False(
            await service.BlocksAsync(
                project.TenantId,
                project.Id,
                RunTriggerSources.IssueIntake,
                default
            )
        );
        Assert.False(
            await service.BlocksAsync(project.TenantId, project.Id, RunTriggerSources.Api, default)
        );
        Assert.False(
            await service.BlocksAsync(
                project.TenantId,
                Guid.NewGuid(),
                RunTriggerSources.Schedule,
                default
            )
        );
    }

    [Fact]
    public async Task Only_critical_source_spend_alerts_for_brakeable_sources_inside_the_window_trip()
    {
        var (db, tenant, project) = await ArrangeAsync();
        await AddAlertAsync(db, project, RunTriggerSources.Api);
        await AddAlertAsync(db, project, RunTriggerSources.PlanRun);
        await AddAlertAsync(
            db,
            project,
            RunTriggerSources.Chat,
            severity: CostAnomalySeverities.Warning
        );
        await AddAlertAsync(
            db,
            project,
            RunTriggerSources.IssueIntake,
            createdUtc: Now.AddHours(-5)
        );
        await AddAlertAsync(
            db,
            project,
            "triage_share_subject",
            rule: CostAnomalyRules.TriageShare
        );
        var service = Create(db, tenant, Enabled(CostBrakeConfigModes.Enforce));

        Assert.Equal(0, await service.EvaluateProjectAsync(project.TenantId, project.Id, default));

        var lenient = Create(
            db,
            tenant,
            Enabled(CostBrakeConfigModes.Enforce, minSeverity: CostAnomalySeverities.Warning)
        );
        Assert.Equal(1, await lenient.EvaluateProjectAsync(project.TenantId, project.Id, default));
        Assert.Equal(RunTriggerSources.Chat, (await db.CostBrakes.SingleAsync()).Source);
    }

    [Theory]
    [InlineData(CostAlertActions.Acknowledge)]
    [InlineData(CostAlertActions.Resolve)]
    public async Task Alerts_an_operator_already_handled_do_not_trip(string action)
    {
        var (db, tenant, project) = await ArrangeAsync();
        var alertId = await AddAlertAsync(db, project, RunTriggerSources.Schedule);
        var lifecycle = CostAlertLifecycle.Open(
            project.TenantId,
            alertId,
            project.Id,
            CostAlertKinds.Anomaly
        );
        lifecycle.Apply(new(action, "ops", "handled"), Now, TimeSpan.FromDays(1));
        db.CostAlertLifecycles.Add(lifecycle);
        await db.SaveChangesAsync();

        var created = await Create(db, tenant, Enabled())
            .EvaluateProjectAsync(project.TenantId, project.Id, default);

        Assert.Equal(0, created);
    }

    [Fact]
    public async Task Tripped_brake_is_not_duplicated_and_release_needs_a_reason_then_stops_the_same_alert_retripping()
    {
        var (db, tenant, project) = await ArrangeAsync();
        await AddAlertAsync(
            db,
            project,
            RunTriggerSources.Schedule,
            createdUtc: Now.AddMinutes(-30)
        );
        var service = Create(db, tenant, Enabled(CostBrakeConfigModes.Enforce));
        await service.EvaluateProjectAsync(project.TenantId, project.Id, default);
        var brake = await db.CostBrakes.AsNoTracking().SingleAsync();

        var again = await service.EvaluateProjectAsync(project.TenantId, project.Id, default);
        var noReason = await Assert.ThrowsAsync<CostBrakeException>(() =>
            service.ReleaseAsync(project.Id, brake.Id, "ops", "  ", default)
        );
        var wrongProject = await service.ReleaseAsync(
            Guid.NewGuid(),
            brake.Id,
            "ops",
            "ok",
            default
        );
        var released = await service.ReleaseAsync(
            project.Id,
            brake.Id,
            "ops",
            "load test finished",
            default
        );
        var retrip = await service.EvaluateProjectAsync(project.TenantId, project.Id, default);
        var twice = await Assert.ThrowsAsync<CostBrakeException>(() =>
            service.ReleaseAsync(project.Id, brake.Id, "ops", "again", default)
        );

        Assert.Equal(0, again);
        Assert.Equal(CostBrakeException.ReasonRequired, noReason.Code);
        Assert.Null(wrongProject);
        Assert.Equal(CostBrakeStates.Released, released!.State);
        Assert.Equal("ops", released.ReleasedBy);
        Assert.False(
            await service.BlocksAsync(
                project.TenantId,
                project.Id,
                RunTriggerSources.Schedule,
                default
            )
        );
        Assert.Equal(0, retrip);
        Assert.Equal(CostBrakeException.AlreadyReleased, twice.Code);
        Assert.Equal(1, await db.AuditEntries.CountAsync(a => a.Action == "cost.brake.released"));
    }

    [Fact]
    public async Task A_newer_alert_after_release_can_trip_the_source_again()
    {
        var (db, tenant, project) = await ArrangeAsync();
        await AddAlertAsync(db, project, RunTriggerSources.Chat, createdUtc: Now.AddMinutes(-60));
        var service = Create(db, tenant, Enabled(CostBrakeConfigModes.Enforce));
        await service.EvaluateProjectAsync(project.TenantId, project.Id, default);
        var first = await db.CostBrakes.AsNoTracking().SingleAsync();
        await service.ReleaseAsync(project.Id, first.Id, "ops", "reviewed", default);
        await AddAlertAsync(
            db,
            project,
            RunTriggerSources.Chat,
            createdUtc: Now.AddMinutes(1),
            subject: "chat"
        );

        var created = await Create(
                db,
                tenant,
                Enabled(CostBrakeConfigModes.Enforce),
                Now.AddMinutes(2)
            )
            .EvaluateProjectAsync(project.TenantId, project.Id, default);

        Assert.Equal(1, created);
        Assert.Equal(2, await db.CostBrakes.CountAsync());
    }

    [Fact]
    public async Task List_returns_the_project_history_newest_first_and_hides_other_projects()
    {
        var (db, tenant, project) = await ArrangeAsync();
        var other = Project.Create(Guid.NewGuid(), project.TenantId, "other");
        db.Projects.Add(other);
        db.CostBrakes.Add(Tripped(project, RunTriggerSources.Chat, CostBrakeModes.DryRun));
        db.CostBrakes.Add(Tripped(other, RunTriggerSources.Chat, CostBrakeModes.DryRun));
        await db.SaveChangesAsync();

        var list = await Create(db, tenant, Enabled()).ListAsync(project.Id, default);

        Assert.Equal(project.Id, Assert.Single(list).ProjectId);
    }

    [Fact]
    public void Domain_and_options_enforce_bounds()
    {
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        var valid = new CostBrakeTrip(
            tenant,
            project,
            RunTriggerSources.Chat,
            CostBrakeModes.Enforce,
            "anomaly:source_spend",
            null
        );

        Assert.Throws<ArgumentException>(() =>
            CostBrake.Trip(valid with { Source = RunTriggerSources.Api }, Now)
        );
        Assert.Throws<ArgumentException>(() => CostBrake.Trip(valid with { Mode = "chaos" }, Now));
        Assert.Throws<ArgumentException>(() =>
            CostBrake.Trip(valid with { ProjectId = Guid.Empty }, Now)
        );
        Assert.Equal(
            CostBrakeException.ReasonTooLong,
            Assert
                .Throws<CostBrakeException>(() =>
                    CostBrake.Trip(valid, Now).Release("ops", new string('x', 501), Now)
                )
                .Code
        );
        Assert.Empty(new CostBrakeOptions().Validate());
        Assert.NotEmpty(new CostBrakeOptions { Mode = "Chaos" }.Validate());
        Assert.NotEmpty(new CostBrakeOptions { TripWindowMinutes = 0 }.Validate());
        Assert.NotEmpty(new CostBrakeOptions { MinSeverity = "info" }.Validate());
        Assert.NotEmpty(new CostBrakeOptions { IssueIntakeDeferMinutes = 241 }.Validate());
        Assert.Equal(CostBrakeModes.DryRun, new CostBrakeOptions().EffectiveMode);
    }

    private static CostBrakeOptions Enabled(
        string mode = CostBrakeConfigModes.DryRun,
        string minSeverity = CostAnomalySeverities.Critical
    ) =>
        new()
        {
            Enabled = true,
            Mode = mode,
            MinSeverity = minSeverity,
        };

    private static CostBrake Tripped(Project project, string source, string mode) =>
        CostBrake.Trip(new(project.TenantId, project.Id, source, mode, "manual", null), Now);

    private sealed class Clock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    private static EfCostBrakeService Create(
        AppDbContext db,
        ITenantContext tenant,
        CostBrakeOptions options,
        DateTime? now = null
    ) =>
        new(
            db,
            tenant,
            Options.Create(options),
            new Clock(now ?? Now),
            NullLogger<EfCostBrakeService>.Instance
        );

    private static async Task<Guid> AddAlertAsync(
        AppDbContext db,
        Project project,
        string source,
        string severity = CostAnomalySeverities.Critical,
        string rule = CostAnomalyRules.SourceSpend,
        DateTime? createdUtc = null,
        string? subject = null
    )
    {
        var created = createdUtc ?? Now.AddMinutes(-10);
        var alert = CostAnomalyAlert.Create(
            new()
            {
                TenantId = project.TenantId,
                ProjectId = project.Id,
                Rule = rule,
                SubjectKey = subject ?? source,
                WindowStartUtc = created.AddHours(-1),
                Severity = severity,
                ObservedValue = 20m,
                BaselineValue = 2m,
                Ratio = 10m,
                Sensitivity = "Medium",
                AlgorithmVersion = CostAnomalyOptions.AlgorithmVersion,
                ExplainJson = "{}",
            },
            created
        );
        db.CostAnomalyAlerts.Add(alert);
        await db.SaveChangesAsync();
        return alert.Id;
    }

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
