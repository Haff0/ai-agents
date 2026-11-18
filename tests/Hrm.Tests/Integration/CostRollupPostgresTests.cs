using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Hrm.Tests.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hrm.Tests.Integration;

/// <summary>
/// Opt-in riêng + database ngẫu nhiên. EnsureCreated chỉ tạo fixture SOURCE MODEL để kiểm lock/rollback/RLS;
/// không kiểm migration/deploy. Sau EF generation vẫn cần migration-backed acceptance riêng.
/// Không gọi CLI và không đọc ConnectionStrings:Default của ứng dụng.
/// </summary>
public sealed class CostRollupPostgresTests
{
    private const string OptIn = "HRM_TEST_COST_ROLLUP_POSTGRES";

    [IntegrationFact(PostgresTestDatabase.Env, OptIn)]
    public async Task Model_only_lock_is_shared_between_contexts_and_failed_replace_rolls_back_previous_day()
    {
        await using var pg = await PostgresTestDatabase.CreateEmptyAsync();
        await using (var schema = pg.NewContext())
            await schema.Database.EnsureCreatedAsync();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var tenantA = new AmbientTenantContext();
        var tenantB = new AmbientTenantContext();
        tenantA.SetTenant(a);
        tenantB.SetTenant(b);
        await using var dbA = Context(pg.ConnectionString, tenantA);
        await CostRollupTestData.SeedAsync(dbA, a, Guid.NewGuid(), 3m);
        await using var dbB = Context(pg.ConnectionString, tenantB);
        await CostRollupTestData.SeedAsync(dbB, b, Guid.NewGuid(), 8m);
        await using (var locker = Context(pg.ConnectionString, tenantA))
        {
            await using var transaction = await locker.Database.BeginTransactionAsync();
            await locker.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock({0})",
                RollupBuilder.AdvisoryKey(a, CostRollupTestData.Day)
            );
            Assert.Equal(
                CostRollupDayStatus.Busy,
                (
                    await Builder(dbA, tenantA).RebuildDayAsync(a, CostRollupTestData.Day, default)
                ).Status
            );
            Assert.Equal(
                CostRollupDayStatus.Completed,
                (
                    await Builder(dbB, tenantB).RebuildDayAsync(b, CostRollupTestData.Day, default)
                ).Status
            );
        }
        var completed = await Builder(dbA, tenantA)
            .RebuildDayAsync(a, CostRollupTestData.Day, default);
        Assert.Equal(CostRollupDayStatus.Completed, completed.Status);
        Assert.Equal(3m, completed.KnownCostUsd);
        var run = await dbA.AgentRuns.SingleAsync();
        run.RecordUsage(10, 20, 9m, "cli");
        await dbA.SaveChangesAsync();
        await using (var failing = Context(pg.ConnectionString, tenantA, new FailRollupSave()))
        {
            var result = await Builder(failing, tenantA)
                .RebuildDayAsync(a, CostRollupTestData.Day, default);
            Assert.Equal(CostRollupDayStatus.Failed, result.Status);
            Assert.Equal("cost_rollup.storage_failure", result.ErrorCode);
            Assert.Empty(failing.ChangeTracker.Entries());
        }
        dbA.ChangeTracker.Clear();
        Assert.Equal(
            3m,
            (
                await dbA.CostRollups.SingleAsync(x => x.Granularity == CostRollupGranularities.Day)
            ).CostUsd
        );
        Assert.Equal(
            8m,
            (
                await dbB.CostRollups.SingleAsync(x => x.Granularity == CostRollupGranularities.Day)
            ).CostUsd
        );
        Assert.Equal(
            9m,
            (
                await Builder(dbA, tenantA).RebuildDayAsync(a, CostRollupTestData.Day, default)
            ).KnownCostUsd
        );
    }

    [IntegrationFact(PostgresTestDatabase.Env, OptIn)]
    public async Task Model_only_rls_hides_other_tenant_and_blocks_cross_tenant_write_without_ef_filter()
    {
        var role = "hrm_cost_" + Guid.NewGuid().ToString("N");
        await using var pg = await PostgresTestDatabase.CreateEmptyAsync();
        try
        {
            var system = new AmbientTenantContext();
            system.SetSystem();
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            await using (var schema = Context(pg.ConnectionString, system))
            {
                await schema.Database.EnsureCreatedAsync();
                schema.CostRollups.AddRange(
                    CostRollupTestData.Row(a, Guid.NewGuid(), CostRollupTestData.Day),
                    CostRollupTestData.Row(b, Guid.NewGuid(), CostRollupTestData.Day)
                );
                await schema.SaveChangesAsync();
                await RowLevelSecurityInstaller.ApplyAsync(schema, enable: true);
            }
            await using var connection = await pg.OpenAsync();
            await ExecAsync(connection, $"CREATE ROLE \"{role}\" NOLOGIN NOSUPERUSER NOBYPASSRLS");
            await ExecAsync(connection, $"GRANT USAGE ON SCHEMA public TO \"{role}\"");
            await ExecAsync(connection, $"GRANT SELECT, UPDATE ON \"CostRollups\" TO \"{role}\"");
            await ExecAsync(connection, $"SET ROLE \"{role}\"");
            await ExecAsync(connection, "SELECT set_config('app.bypass_rls', 'off', false)");
            await using (
                var count = new NpgsqlCommand("SELECT count(*) FROM \"CostRollups\"", connection)
            )
                Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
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
            await using (
                var count = new NpgsqlCommand("SELECT count(*) FROM \"CostRollups\"", connection)
            )
                Assert.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync()));
            await using (
                var write = new NpgsqlCommand(
                    "UPDATE \"CostRollups\" SET \"TenantId\" = @other",
                    connection
                )
            )
            {
                write.Parameters.AddWithValue("other", b);
                var error = await Assert.ThrowsAsync<PostgresException>(() =>
                    write.ExecuteNonQueryAsync()
                );
                Assert.Equal("42501", error.SqlState);
            }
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

    private static RollupBuilder Builder(AppDbContext db, ITenantContext tenant) =>
        new(
            db,
            tenant,
            Options.Create(new CostRollupOptions()),
            Options.Create(new RetentionOptions()),
            new CostRollupTestData.Clock()
        );

    private static async Task ExecAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class FailRollupSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            if (
                eventData
                    .Context!.ChangeTracker.Entries<CostRollup>()
                    .Any(x => x.State == EntityState.Added)
            )
                throw new InvalidOperationException("Injected model-only replace failure.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
