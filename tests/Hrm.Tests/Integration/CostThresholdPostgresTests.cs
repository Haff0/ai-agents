using System.Data.Common;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Hrm.Tests.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Hrm.Tests.Integration;

/// <summary>
/// Opt-in kép, database random. EnsureCreated chỉ là fixture source model, không phải migration/deploy proof.
/// Không gọi CLI/app/notification network hoặc dùng ConnectionStrings:Default của ứng dụng.
/// </summary>
public sealed class CostThresholdPostgresTests
{
    private const string OptIn = "HRM_TEST_COST_THRESHOLD_POSTGRES";

    [IntegrationFact(PostgresTestDatabase.Env, OptIn)]
    public async Task Model_only_lock_atomic_outbox_dedupe_and_null_period_constraint()
    {
        await using var pg = await PostgresTestDatabase.CreateEmptyAsync();
        await CreateModelAsync(pg);
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = Context(pg.ConnectionString, tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "owner")
        );
        await AssertBusyLockAsync(db, tenant, budget, pg);
        await AssertRollbackFailureAsync(pg, tenant, budget);
        await AssertRollbackStateAsync(db);
        Assert.Equal(
            1,
            (await Evaluator(db, tenant).EvaluateBudgetAsync(id, budget.Id, default)).AlertsCreated
        );
        await using (var replay = Context(pg.ConnectionString, tenant))
            Assert.Equal(
                CostThresholdEvaluationStatus.NoChange,
                (await Evaluator(replay, tenant).EvaluateBudgetAsync(id, budget.Id, default)).Status
            );
        Assert.Equal(1, await db.CostAlerts.CountAsync());
        Assert.Equal(1, await db.AuditEntries.CountAsync());
        Assert.Equal(1, await db.NotificationDeliveries.CountAsync());

        await AssertNullPeriodRejectedAsync(db);
    }

    [IntegrationFact(PostgresTestDatabase.Env, OptIn)]
    public async Task Model_only_uuid_keyset_page_uses_same_order_as_shared_band_comparator()
    {
        await using var pg = await PostgresTestDatabase.CreateEmptyAsync();
        await CreateModelAsync(pg);
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = Context(pg.ConnectionString, tenant);
        var project = Guid.NewGuid();
        var ids = new[]
        {
            Guid.Parse("00000100-0000-0000-0000-000000000000"),
            Guid.Parse("00000001-ffff-0000-0000-000000000000"),
            Guid.Parse("00000001-0000-ffff-0000-000000000000"),
        };
        foreach (var budgetId in ids)
            await ThresholdTestData.SeedAsync(
                db,
                new BudgetSeed(id, project, 81m)
                {
                    PlanId = budgetId.ToString("N"),
                    BudgetId = budgetId,
                }
            );
        var evaluator = Evaluator(db, tenant);
        var first = await evaluator.ReadBudgetPageAsync(id, null, 2, default);
        Assert.True(first.HasMore);
        Assert.Equal(new[] { ids[2], ids[1] }, first.BudgetIds);
        Assert.True(CostThresholdGuidOrder.Compare(ids[2], ids[1]) < 0);
        var last = await evaluator.ReadBudgetPageAsync(id, first.LastBudgetId, 2, default);
        Assert.False(last.HasMore);
        Assert.Equal(new[] { ids[0] }, last.BudgetIds);
    }

    [IntegrationFact(PostgresTestDatabase.Env, OptIn)]
    public async Task Model_only_both_cost_tables_use_force_rls_without_ef_filter_and_reject_cross_tenant_write()
    {
        var role = "hrm_cost_threshold_" + Guid.NewGuid().ToString("N");
        var pg = await PostgresTestDatabase.CreateEmptyAsync();
        try
        {
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            await SeedRlsModelAsync(pg, a, b);
            await using var connection = await pg.OpenAsync();
            await AssumeRestrictedRoleAsync(connection, role);
            Assert.Equal(0L, await CountAsync(connection, "CostAlerts"));
            Assert.Equal(0L, await CountAsync(connection, "CostPolicies"));
            await SetRlsTenantAsync(connection, a);
            Assert.Equal(1L, await CountAsync(connection, "CostAlerts"));
            Assert.Equal(1L, await CountAsync(connection, "CostPolicies"));
            await AssertCrossTenantWriteAsync(connection, b);
        }
        finally
        {
            await pg.DisposeAsync();
            await using var admin = new NpgsqlConnection(
                Environment.GetEnvironmentVariable(PostgresTestDatabase.Env)!
            );
            await admin.OpenAsync();
            await ExecAsync(admin, $"DROP ROLE IF EXISTS \"{role}\"");
        }
    }

    private static CostAlert Alert(Guid tenant) =>
        CostAlert.Create(
            new CostAlertSnapshot
            {
                TenantId = tenant,
                ProjectId = Guid.NewGuid(),
                BudgetId = Guid.NewGuid(),
                Scope = BudgetScope.Day,
                ScopeKey = "2026-10-30",
                PeriodStartUtc = ThresholdTestData.Day,
                PeriodEndUtc = ThresholdTestData.Day.AddDays(1),
                ThresholdPercent = 80,
                LimitUsd = 100m,
                SpentUsd = 81m,
                ObservedReservedUsd = 0m,
                ActiveReservedUsd = 0m,
            },
            ThresholdTestData.Day.AddHours(12)
        );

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

    private static EfCostThresholdEvaluator Evaluator(AppDbContext db, ITenantContext tenant) =>
        new(
            new CostThresholdTenantSession(db, tenant),
            new CostThresholdRuntime(
                new CostThresholdOptions(),
                new NotificationOptions(),
                new ThresholdTestData.Clock()
            ),
            NullLogger<EfCostThresholdEvaluator>.Instance
        );

    private static async Task ExecAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string table)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT count(*) FROM \"{table}\"",
            connection
        );
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private sealed class FailAfterAlertInsert : DbCommandInterceptor
    {
        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default
        )
        {
            if (
                command.CommandText.Contains("INSERT INTO \"CostAlerts\"", StringComparison.Ordinal)
            )
            {
                result.Dispose();
                throw new InvalidOperationException(
                    "Injected failure after alert SQL, before unit commit."
                );
            }
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default
        )
        {
            if (
                command.CommandText.Contains("INSERT INTO \"CostAlerts\"", StringComparison.Ordinal)
            )
                throw new InvalidOperationException(
                    "Injected failure after alert SQL, before unit commit."
                );
            return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    private static async Task CreateModelAsync(PostgresTestDatabase pg)
    {
        await using (var schema = pg.NewContext())
            await schema.Database.EnsureCreatedAsync();
    }

    private static async Task AssertBusyLockAsync(
        AppDbContext db,
        AmbientTenantContext tenant,
        Budget budget,
        PostgresTestDatabase pg
    )
    {
        await using (var locker = Context(pg.ConnectionString, tenant))
        {
            await using var transaction = await locker.Database.BeginTransactionAsync();
            await locker.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock({0})",
                EfCostThresholdEvaluator.AdvisoryKey(budget.TenantId, budget.Id)
            );
            Assert.Equal(
                CostThresholdEvaluationStatus.Busy,
                (
                    await Evaluator(db, tenant)
                        .EvaluateBudgetAsync(budget.TenantId, budget.Id, default)
                ).Status
            );
        }
    }

    private static async Task AssertRollbackFailureAsync(
        PostgresTestDatabase pg,
        AmbientTenantContext tenant,
        Budget budget
    )
    {
        await using (var failed = Context(pg.ConnectionString, tenant, new FailAfterAlertInsert()))
        {
            Assert.Equal(
                "storage_failure",
                (
                    await Evaluator(failed, tenant)
                        .EvaluateBudgetAsync(budget.TenantId, budget.Id, default)
                ).Reason
            );
            Assert.Empty(failed.ChangeTracker.Entries());
        }
    }

    private static async Task AssertRollbackStateAsync(AppDbContext db)
    {
        Assert.Equal(0, await db.CostAlerts.CountAsync());
        Assert.Equal(0, await db.AuditEntries.CountAsync());
        Assert.Equal(0, await db.NotificationDeliveries.CountAsync());
        Assert.Equal(81m, (await db.Budgets.SingleAsync()).SpentUsd);
    }

    private static async Task SeedRlsModelAsync(PostgresTestDatabase pg, Guid a, Guid b)
    {
        var system = new AmbientTenantContext();
        system.SetSystem();
        await using (var schema = Context(pg.ConnectionString, system))
        {
            await schema.Database.EnsureCreatedAsync();
            schema.CostPolicies.AddRange(
                CostPolicy.Create(
                    new CostPolicyDefinition(a, null, [80, 100]),
                    ThresholdTestData.Day
                ),
                CostPolicy.Create(
                    new CostPolicyDefinition(b, null, [80, 100]),
                    ThresholdTestData.Day
                )
            );
            schema.CostAlerts.AddRange(Alert(a), Alert(b));
            await schema.SaveChangesAsync();
            await RowLevelSecurityInstaller.ApplyAsync(schema, enable: true);
        }
    }

    private static async Task AssumeRestrictedRoleAsync(NpgsqlConnection connection, string role)
    {
        await ExecAsync(connection, $"CREATE ROLE \"{role}\" NOLOGIN NOSUPERUSER NOBYPASSRLS");
        await ExecAsync(connection, $"GRANT USAGE ON SCHEMA public TO \"{role}\"");
        await ExecAsync(
            connection,
            $"GRANT SELECT, UPDATE ON \"CostAlerts\", \"CostPolicies\" TO \"{role}\""
        );
        await ExecAsync(connection, $"SET ROLE \"{role}\"");
        await ExecAsync(
            connection,
            "SELECT set_config('app.bypass_rls', 'off', false), set_config('app.tenant_id', '', false)"
        );
    }

    private static async Task SetRlsTenantAsync(NpgsqlConnection connection, Guid a)
    {
        await using (
            var scope = new NpgsqlCommand(
                "SELECT set_config('app.tenant_id', @tenant, false)",
                connection
            )
        )
        {
            scope.Parameters.AddWithValue("tenant", a.ToString("D"));
            await scope.ExecuteNonQueryAsync();
        }
    }

    private static async Task AssertCrossTenantWriteAsync(NpgsqlConnection connection, Guid b)
    {
        await using var write = new NpgsqlCommand(
            "UPDATE \"CostAlerts\" SET \"TenantId\" = @other",
            connection
        );
        write.Parameters.AddWithValue("other", b);
        Assert.Equal(
            "42501",
            (
                await Assert.ThrowsAsync<PostgresException>(() => write.ExecuteNonQueryAsync())
            ).SqlState
        );
    }

    private static async Task AssertNullPeriodRejectedAsync(AppDbContext db)
    {
        var alert = await db.CostAlerts.SingleAsync();
        db.Entry(alert).Property(x => x.PeriodEndUtc).CurrentValue = null;
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23514", Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }
}
