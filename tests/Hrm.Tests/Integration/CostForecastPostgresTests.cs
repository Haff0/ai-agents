using System.Data.Common;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hrm.Tests.Integration;

/// <summary>
/// Opt-in kép, database random. EnsureCreated chỉ là fixture source model, không phải migration/deploy proof.
/// Không gọi CLI/app/network hoặc dùng ConnectionStrings:Default của ứng dụng.
/// </summary>
public sealed class CostForecastPostgresTests
{
    private const string OptIn = "HRM_TEST_COST_FORECAST_POSTGRES";

    [IntegrationFact(PostgresTestDatabase.Env, OptIn)]
    public async Task Model_only_busy_lock_atomic_alert_audit_rollback_and_unique_dedupe()
    {
        await using var pg = await PostgresTestDatabase.CreateEmptyAsync();
        await CreateModelAsync(pg);
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = Context(pg.ConnectionString, tenant);
        var budget = await ForecastPersistenceData.SeedMonthBudgetAsync(db, id, 300m);
        await ForecastPersistenceData.SeedCoverageAsync(db, budget);

        await AssertBusyAsync(db, tenant, budget, pg);
        await AssertRolledBackAsync(pg, tenant, budget);
        Assert.Equal(0, await db.CostForecastAlerts.CountAsync());
        Assert.Equal(0, await db.AuditEntries.CountAsync());

        var created = await Service(db, tenant).EvaluateBudgetAsync(id, budget.Id, default);
        Assert.Equal(CostForecastEvaluationStatus.Created, created.Status);
        await using var replay = Context(pg.ConnectionString, tenant);
        var again = await Service(replay, tenant).EvaluateBudgetAsync(id, budget.Id, default);
        Assert.Equal(CostForecastEvaluationStatus.NoChange, again.Status);
        Assert.Equal(1, await db.CostForecastAlerts.CountAsync());
        Assert.Equal(1, await db.AuditEntries.CountAsync());
    }

    [IntegrationFact(PostgresTestDatabase.Env, OptIn)]
    public async Task Model_only_marker_and_rollup_rows_commit_or_roll_back_together()
    {
        await using var pg = await PostgresTestDatabase.CreateEmptyAsync();
        await CreateModelAsync(pg);
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = Context(pg.ConnectionString, tenant);
        await CostRollupTestData.SeedAsync(db, id, Guid.NewGuid(), 1m);
        var day = CostRollupTestData.Day;
        Assert.Equal(
            CostRollupDayStatus.Completed,
            (await Builder(db, tenant).RebuildDayAsync(id, day, default)).Status
        );
        var before = await db.CostRollupCoverages.AsNoTracking().SingleAsync();
        var rowsBefore = await db.CostRollups.CountAsync();

        await using var failing = Context(
            pg.ConnectionString,
            tenant,
            new FailAfterInsert("CostRollupCoverages")
        );
        var failed = await Builder(failing, tenant).RebuildDayAsync(id, day, default);

        Assert.Equal(CostRollupDayStatus.Failed, failed.Status);
        var after = await db.CostRollupCoverages.AsNoTracking().SingleAsync();
        Assert.Equal(before.CompletedUtc, after.CompletedUtc);
        Assert.Equal(rowsBefore, await db.CostRollups.CountAsync());
        await AssertWindowConstraintAsync(db, id);
    }

    private static async Task AssertBusyAsync(
        AppDbContext db,
        AmbientTenantContext tenant,
        Budget budget,
        PostgresTestDatabase pg
    )
    {
        await using var locker = Context(pg.ConnectionString, tenant);
        await using var transaction = await locker.Database.BeginTransactionAsync();
        await locker.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0})",
            EfCostForecastService.AdvisoryKey(budget.TenantId, budget.Id)
        );
        var busy = await Service(db, tenant)
            .EvaluateBudgetAsync(budget.TenantId, budget.Id, default);
        Assert.Equal(CostForecastEvaluationStatus.Busy, busy.Status);
    }

    private static async Task AssertRolledBackAsync(
        PostgresTestDatabase pg,
        AmbientTenantContext tenant,
        Budget budget
    )
    {
        await using var failed = Context(
            pg.ConnectionString,
            tenant,
            new FailAfterInsert("CostForecastAlerts")
        );
        var result = await Service(failed, tenant)
            .EvaluateBudgetAsync(budget.TenantId, budget.Id, default);
        Assert.Equal(CostForecastReasons.StorageFailure, result.Reason);
        Assert.Empty(failed.ChangeTracker.Entries());
    }

    private static async Task AssertWindowConstraintAsync(AppDbContext db, Guid tenantId)
    {
        var marker = await db.CostRollupCoverages.SingleAsync(x => x.TenantId == tenantId);
        db.Entry(marker).Property(x => x.ReadThroughUtc).CurrentValue = marker.DayUtc.AddDays(2);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23514", Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    private static AppDbContext Context(
        string connection,
        ITenantContext tenant,
        params IInterceptor[] interceptors
    ) =>
        new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connection)
                .AddInterceptors(interceptors)
                .Options,
            tenant
        );

    private static EfCostForecastService Service(AppDbContext db, ITenantContext tenant)
    {
        var session = new CostForecastTenantSession(db, tenant);
        var runtime = new CostForecastRuntime(new(), new ForecastPersistenceData.FixedClock());
        return new(
            session,
            runtime,
            new CostForecastSnapshotReader(session, runtime),
            NullLogger<EfCostForecastService>.Instance
        );
    }

    private static RollupBuilder Builder(AppDbContext db, ITenantContext tenant) =>
        new(
            db,
            tenant,
            Options.Create(new CostRollupOptions()),
            Options.Create(new RetentionOptions()),
            new CostRollupTestData.Clock()
        );

    private static async Task CreateModelAsync(PostgresTestDatabase pg)
    {
        await using var schema = pg.NewContext();
        await schema.Database.EnsureCreatedAsync();
    }

    private sealed class FailAfterInsert(string table) : DbCommandInterceptor
    {
        private bool IsTargetInsert(DbCommand command) =>
            command.CommandText.Contains($"INSERT INTO \"{table}\"", StringComparison.Ordinal);

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default
        )
        {
            if (!IsTargetInsert(command))
                return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
            result.Dispose();
            throw new InvalidOperationException("Injected failure after insert, before commit.");
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default
        ) =>
            IsTargetInsert(command)
                ? throw new InvalidOperationException(
                    "Injected failure after insert, before commit."
                )
                : base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
    }
}
