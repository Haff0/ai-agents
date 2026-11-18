using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Hrm.Tests.Integration;

/// <summary>
/// Áp dụng chuỗi migration lên Postgres thật (plan 016). Mỗi test dùng một database riêng, xoá khi xong.
/// Cần <c>HRM_TEST_POSTGRES</c> trỏ tới server có quyền CREATEDB; thiếu biến thì tự Skip.
/// </summary>
public class MigrationsPostgresTests
{
    private const string Env = PostgresTestDatabase.Env;

    private static async Task<List<string>> QueryStringsAsync(NpgsqlConnection conn, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(reader.GetString(0));
        return rows;
    }

    [IntegrationFact(Env)]
    public async Task Ap_chuoi_migration_len_db_trong_tao_dung_schema_va_chay_lai_la_no_op()
    {
        await using var pg = await PostgresTestDatabase.CreateEmptyAsync();

        await using (var ctx = pg.NewContext())
        {
            var all = ctx.Database.GetMigrations().ToList();
            Assert.Equal(all, (await ctx.Database.GetPendingMigrationsAsync()).ToList());
            await ctx.Database.MigrateAsync();
            Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
            Assert.Equal(all, (await ctx.Database.GetAppliedMigrationsAsync()).ToList());
        }

        await using var conn = await pg.OpenAsync();
        var tables = await QueryStringsAsync(
            conn,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'"
        );
        Assert.Contains("WorkRequests", tables);
        Assert.Contains("AgentRuns", tables);
        Assert.Contains("Employees", tables);
        Assert.Contains("__EFMigrationsHistory", tables);

        // Cột/ràng buộc khớp WorkRequestConfiguration & AgentRunConfiguration.
        var idempotencyKey = await QueryStringsAsync(
            conn,
            "SELECT data_type || ':' || character_maximum_length FROM information_schema.columns "
                + "WHERE table_name = 'WorkRequests' AND column_name = 'IdempotencyKey'"
        );
        Assert.Equal("character varying:128", Assert.Single(idempotencyKey));

        var indexes = await QueryStringsAsync(
            conn,
            "SELECT indexname || '|' || indexdef FROM pg_indexes WHERE schemaname = 'public'"
        );
        Assert.Contains(
            indexes,
            i =>
                i.StartsWith("IX_WorkRequests_TenantId_IdempotencyKey|", StringComparison.Ordinal)
                && i.Contains("UNIQUE", StringComparison.Ordinal)
        );
        Assert.Contains(
            indexes,
            i => i.StartsWith("IX_WorkRequests_Status_CreatedUtc|", StringComparison.Ordinal)
        );
        Assert.Contains(
            indexes,
            i => i.StartsWith("IX_AgentRuns_WorkRequestId|", StringComparison.Ordinal)
        );

        // Chạy lại lần 2 phải là no-op (cùng cách `hrm-migrate` được chạy lại khi `docker compose up`).
        await using var again = pg.NewContext();
        var before = (await again.Database.GetAppliedMigrationsAsync()).ToList();
        await again.Database.MigrateAsync();
        Assert.Equal(before, (await again.Database.GetAppliedMigrationsAsync()).ToList());
    }

    [IntegrationFact(Env)]
    public async Task Script_idempotent_chay_hai_lan_khong_loi_va_cho_cung_schema_voi_Migrate()
    {
        string script;
        // Sinh script không mở kết nối nên dùng context với chuỗi dự phòng offline.
        await using (var gen = AppDbContextFactory.Create(null))
            script = gen.GetService<IMigrator>()
                .GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);

        await using var pg = await PostgresTestDatabase.CreateEmptyAsync();
        await using (var conn = await pg.OpenAsync())
        {
            for (var i = 0; i < 2; i++)
            {
                await using var cmd = new NpgsqlCommand(script, conn);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        // Lịch sử do script ghi phải được EF nhận ra: không còn migration chờ.
        await using var ctx = pg.NewContext();
        Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());

        await using var check = await pg.OpenAsync();
        var tables = await QueryStringsAsync(
            check,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'"
        );
        Assert.Contains("WorkRequests", tables);
        Assert.Contains("AgentRuns", tables);
    }

    [IntegrationFact(Env)]
    public async Task Rollback_ve_migration_0_xoa_bang_nghiep_vu_bang_Down()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();

        await using (var ctx = pg.NewContext())
            await ctx.GetService<IMigrator>().MigrateAsync("0");

        await using var conn = await pg.OpenAsync();
        var tables = await QueryStringsAsync(
            conn,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'"
        );
        Assert.DoesNotContain("WorkRequests", tables);
        Assert.DoesNotContain("AgentRuns", tables);
        Assert.DoesNotContain("Employees", tables);
    }

    [IntegrationFact(Env)]
    public async Task Schema_tu_migration_dung_duoc_cho_repository_round_trip()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var id = Guid.NewGuid();

        await using (var db = pg.NewContext())
            await new WorkRepository(db).AddAsync(
                new WorkRequest(id, "t", "d", "https://r", "main", "patch", "idem-1"),
                default
            );

        await using (var db = pg.NewContext())
        {
            var repo = new WorkRepository(db);
            var w = await repo.GetAsync(id, default);
            Assert.NotNull(w);
            w!.MarkRunning();
            await repo.UpdateAsync(w, default);
            var run = AgentRun.Start(id, "claude", "m", "t");
            await repo.AddRunAsync(run, default);
            run.Complete("{\"ok\":true}");
            await repo.UpdateRunAsync(run, default);
        }

        // Unique index trên IdempotencyKey đến từ migration, không phải từ EnsureCreated.
        await using (var db = pg.NewContext())
        {
            var dup = new WorkRequest(Guid.NewGuid(), "t2", "d", null, null, null, "idem-1");
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                new WorkRepository(db).AddAsync(dup, default)
            );
        }

        await using (var db = pg.NewContext())
        {
            var repo = new WorkRepository(db);
            Assert.Equal(WorkRequestStatus.Running, (await repo.GetAsync(id, default))!.Status);
            var runs = await repo.GetRunsAsync(id, default);
            Assert.Single(runs);
            Assert.Equal(AgentRunStatus.Completed, runs[0].Status);
        }
    }
}
