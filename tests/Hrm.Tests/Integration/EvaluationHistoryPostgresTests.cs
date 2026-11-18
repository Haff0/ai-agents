using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Evaluation;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Tests.Integration;

public sealed class EvaluationHistoryPostgresTests
{
    [IntegrationFact(PostgresTestDatabase.Env)]
    public async Task Migrated_history_persists_updates_and_filters_tenants()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var id = Guid.NewGuid();
        var tenant = new AmbientTenantContext();
        tenant.SetTenant(a);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(pg.ConnectionString)
            .Options;
        await using (var db = new AppDbContext(options, tenant))
        {
            var store = new EfEvaluationHistoryStore(db);
            await store.SaveAsync(id, a, false, "running", "{}", default);
            await store.SaveAsync(id, a, false, "completed", "{\"score\":100}", default);
        }
        await using (var db = new AppDbContext(options, tenant))
        {
            var row = await db.EvaluationExperiments.SingleAsync();
            Assert.Equal("completed", row.State);
            Assert.Contains("100", row.ReportJson);
            tenant.SetTenant(b);
            Assert.Empty(await db.EvaluationExperiments.ToListAsync());
        }
    }

    [IntegrationFact(PostgresTestDatabase.Env)]
    public async Task History_raw_query_respects_rls_with_restricted_role()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var role = "hrm_eval_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            await using (var db = pg.NewContext())
            {
                var store = new EfEvaluationHistoryStore(db);
                await store.SaveAsync(Guid.NewGuid(), a, false, "completed", "{}", default);
                await store.SaveAsync(Guid.NewGuid(), b, false, "completed", "{}", default);
                await RowLevelSecurityInstaller.ApplyAsync(db, true);
            }
            await using (var admin = await pg.OpenAsync())
            {
                await using var create = new NpgsqlCommand(
                    $"CREATE ROLE \"{role}\" LOGIN PASSWORD 'eval-test-only' NOSUPERUSER NOBYPASSRLS; GRANT USAGE ON SCHEMA public TO \"{role}\"; GRANT SELECT ON \"EvaluationExperiments\" TO \"{role}\"",
                    admin
                );
                await create.ExecuteNonQueryAsync();
            }
            var cs = new NpgsqlConnectionStringBuilder(pg.ConnectionString)
            {
                Username = role,
                Password = "eval-test-only",
                Pooling = false,
            }.ConnectionString;
            await using (var conn = new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using var count = new NpgsqlCommand(
                    "SELECT count(*) FROM \"EvaluationExperiments\"",
                    conn
                );
                Assert.Equal(0L, await count.ExecuteScalarAsync());
                await using var set = new NpgsqlCommand(
                    "SELECT set_config('app.tenant_id', @tenant, false)",
                    conn
                );
                set.Parameters.AddWithValue("tenant", a.ToString());
                await set.ExecuteNonQueryAsync();
                Assert.Equal(1L, await count.ExecuteScalarAsync());
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = await pg.OpenAsync();
            await using var drop = new NpgsqlCommand(
                $"DROP OWNED BY \"{role}\"; DROP ROLE IF EXISTS \"{role}\"",
                admin
            );
            await drop.ExecuteNonQueryAsync();
        }
    }
}
