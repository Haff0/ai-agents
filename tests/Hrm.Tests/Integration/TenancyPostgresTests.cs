using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hrm.Tests.Integration;

/// <summary>
/// Plan 015 trên Postgres thật (cần <c>HRM_TEST_POSTGRES</c> với quyền CREATEDB và CREATEROLE; thiếu biến thì tự Skip):
/// migration gán dữ liệu cũ vào project mặc định, và RLS chặn truy vấn thô thiếu filter.
/// </summary>
public class TenancyPostgresTests
{
    private const string Env = PostgresTestDatabase.Env;

    private static async Task<long> ScalarAsync(
        NpgsqlConnection conn,
        string sql,
        params (string Name, object Value)[] parameters
    )
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task ExecAsync(
        NpgsqlConnection conn,
        string sql,
        params (string Name, object Value)[] parameters
    )
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }

    [IntegrationFact(Env)]
    public async Task Migration_gan_du_lieu_cu_vao_tenant_va_project_mac_dinh_khong_mat_ban_ghi()
    {
        await using var pg = await PostgresTestDatabase.CreateEmptyAsync();

        string baseline;
        await using (var ctx = pg.NewContext())
        {
            baseline = ctx
                .Database.GetMigrations()
                .Single(m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
            await ctx.GetService<IMigrator>().MigrateAsync(baseline);
        }

        // Dữ liệu "cũ": chèn theo schema baseline (chưa có cột tenant/project).
        var legacyIds = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        await using (var conn = await pg.OpenAsync())
        {
            foreach (var id in legacyIds)
            {
                await ExecAsync(
                    conn,
                    "INSERT INTO \"WorkRequests\" (\"Id\",\"Title\",\"Description\",\"Status\",\"CreatedUtc\",\"UpdatedUtc\") "
                        + "VALUES (@id,'legacy','d','Queued',now(),now())",
                    ("id", id)
                );
                await ExecAsync(
                    conn,
                    "INSERT INTO \"AgentRuns\" (\"Id\",\"WorkRequestId\",\"Cli\",\"Model\",\"Tier\",\"Status\",\"StartedUtc\") "
                        + "VALUES (@rid,@id,'claude','m','T2','Completed',now())",
                    ("rid", Guid.NewGuid()),
                    ("id", id)
                );
            }
        }

        await using (var ctx = pg.NewContext())
            await ctx.Database.MigrateAsync();

        await using (var conn = await pg.OpenAsync())
        {
            Assert.Equal(3, await ScalarAsync(conn, "SELECT count(*) FROM \"WorkRequests\""));
            Assert.Equal(3, await ScalarAsync(conn, "SELECT count(*) FROM \"AgentRuns\""));
            Assert.Equal(
                3,
                await ScalarAsync(
                    conn,
                    "SELECT count(*) FROM \"WorkRequests\" WHERE \"TenantId\" = @t AND \"ProjectId\" = @p",
                    ("t", DefaultIds.TenantId),
                    ("p", DefaultIds.ProjectId)
                )
            );
            Assert.Equal(
                3,
                await ScalarAsync(
                    conn,
                    "SELECT count(*) FROM \"AgentRuns\" WHERE \"TenantId\" = @t",
                    ("t", DefaultIds.TenantId)
                )
            );
            Assert.Equal(
                1,
                await ScalarAsync(
                    conn,
                    "SELECT count(*) FROM \"Tenants\" WHERE \"Id\" = @t",
                    ("t", DefaultIds.TenantId)
                )
            );
            Assert.Equal(
                1,
                await ScalarAsync(
                    conn,
                    "SELECT count(*) FROM \"Projects\" WHERE \"Id\" = @p AND \"IsDefault\" = TRUE",
                    ("p", DefaultIds.ProjectId)
                )
            );
        }

        // Ứng dụng đọc được dữ liệu cũ qua filter của tenant mặc định, và code cũ (không nêu tenant) vẫn ghi được.
        var ambient = new AmbientTenantContext();
        ambient.SetTenant(DefaultIds.TenantId, "legacy");
        await using (var ctx = AppDbContextFactoryWith(pg.ConnectionString, ambient))
        {
            var repo = new WorkRepository(ctx);
            Assert.Equal(3, (await repo.ListAsync(null, 0, 50, default)).Total);
            Assert.NotNull(await repo.GetAsync(legacyIds[0], default));
        }

        // Down: về baseline không mất dòng nào.
        await using (var ctx = pg.NewContext())
            await ctx.GetService<IMigrator>().MigrateAsync(baseline);
        await using (var conn = await pg.OpenAsync())
            Assert.Equal(3, await ScalarAsync(conn, "SELECT count(*) FROM \"WorkRequests\""));
    }

    private static AppDbContext AppDbContextFactoryWith(
        string connectionString,
        ITenantContext tenant,
        params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors
    )
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString);
        if (interceptors.Length > 0)
            builder.AddInterceptors(interceptors);
        return new AppDbContext(builder.Options, tenant);
    }

    [IntegrationFact(Env)]
    public async Task Rls_chan_truy_van_tho_thieu_filter_va_tat_duoc_bang_cau_hinh()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var role = "hrm_rls_" + Guid.NewGuid().ToString("N")[..12];
        const string password = "rls-test-only";

        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        try
        {
            // Seed bằng kết nối quản trị (superuser bỏ qua RLS) TRƯỚC khi bật RLS.
            await using (var admin = await pg.OpenAsync())
            {
                foreach (var t in new[] { tenantA, tenantB })
                {
                    var project = DefaultIds.ProjectIdFor(t);
                    await ExecAsync(
                        admin,
                        "INSERT INTO \"Tenants\" (\"Id\",\"Name\",\"CreatedUtc\") VALUES (@t,'T',now())",
                        ("t", t)
                    );
                    await ExecAsync(
                        admin,
                        "INSERT INTO \"Projects\" (\"Id\",\"TenantId\",\"Name\",\"DefaultBranch\",\"IsDefault\",\"CreatedUtc\",\"UpdatedUtc\") "
                            + "VALUES (@p,@t,'Default','main',TRUE,now(),now())",
                        ("p", project),
                        ("t", t)
                    );
                    for (var i = 0; i < 2; i++)
                        await ExecAsync(
                            admin,
                            "INSERT INTO \"WorkRequests\" (\"Id\",\"TenantId\",\"ProjectId\",\"Title\",\"Description\",\"Status\",\"CreatedUtc\",\"UpdatedUtc\") "
                                + "VALUES (@id,@t,@p,'t','d','Queued',now(),now())",
                            ("id", Guid.NewGuid()),
                            ("t", t),
                            ("p", project)
                        );
                }

                await ExecAsync(
                    admin,
                    $"CREATE ROLE \"{role}\" LOGIN PASSWORD '{password}' NOSUPERUSER NOBYPASSRLS"
                );
                await ExecAsync(admin, $"GRANT USAGE ON SCHEMA public TO \"{role}\"");
                await ExecAsync(
                    admin,
                    $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO \"{role}\""
                );
            }

            // Bật RLS bằng đúng đường chạy của ứng dụng (script idempotent; chạy hai lần không lỗi).
            var system = new AmbientTenantContext();
            system.SetSystem();
            await using (var adminCtx = AppDbContextFactoryWith(pg.ConnectionString, system))
            {
                foreach (var work in await adminCtx.WorkRequests.ToListAsync())
                {
                    work.MarkRunning();
                    adminCtx.ApprovalRequests.Add(
                        ApprovalRequest.Create(
                            work,
                            ApprovalStage.Plan,
                            "private tenant plan",
                            new[] { "review" },
                            DateTime.UtcNow,
                            TimeSpan.FromHours(24)
                        )
                    );
                    work.AwaitApproval();
                }
                await adminCtx.SaveChangesAsync();
                await RowLevelSecurityInstaller.ApplyAsync(adminCtx, enable: true);
                await RowLevelSecurityInstaller.ApplyAsync(adminCtx, enable: true);
            }

            var restricted = new NpgsqlConnectionStringBuilder(pg.ConnectionString)
            {
                Username = role,
                Password = password,
            }.ConnectionString;
            var rlsOn = Options.Create(
                new TenancyOptions { RowLevelSecurity = { Enabled = true } }
            );

            // 1) Truy vấn thô, không đặt app.tenant_id: không thấy gì.
            await using (var conn = new NpgsqlConnection(restricted))
            {
                await conn.OpenAsync();
                Assert.Equal(0, await ScalarAsync(conn, "SELECT count(*) FROM \"WorkRequests\""));
                Assert.Equal(
                    0,
                    await ScalarAsync(conn, "SELECT count(*) FROM \"ApprovalRequests\"")
                );
            }

            // 2) Qua EF với interceptor nhưng BỎ filter của EF: vẫn chỉ thấy dữ liệu của tenant đang đặt.
            var ctxA = new AmbientTenantContext();
            ctxA.SetTenant(tenantA, "alice");
            await using (
                var db = AppDbContextFactoryWith(
                    restricted,
                    ctxA,
                    new TenantSessionInterceptor(ctxA, rlsOn)
                )
            )
            {
                var rows = await db.WorkRequests.IgnoreQueryFilters().AsNoTracking().ToListAsync();
                Assert.Equal(2, rows.Count);
                Assert.All(rows, r => Assert.Equal(tenantA, r.TenantId));

                var other = await db
                    .WorkRequests.IgnoreQueryFilters()
                    .Where(w => w.TenantId == tenantB)
                    .CountAsync();
                Assert.Equal(0, other); // truy vấn trực tiếp xin dữ liệu tenant B cũng rỗng
                var approvals = await db
                    .ApprovalRequests.IgnoreQueryFilters()
                    .AsNoTracking()
                    .ToListAsync();
                Assert.Equal(2, approvals.Count);
                Assert.All(approvals, a => Assert.Equal(tenantA, a.TenantId));
                Assert.Equal(
                    0,
                    await db
                        .ApprovalRequests.IgnoreQueryFilters()
                        .CountAsync(a => a.TenantId == tenantB)
                );
            }

            // 3) Ghi sang tenant khác bị DB từ chối (WITH CHECK), kể cả khi code bỏ qua lớp bảo vệ của EF.
            await using (var conn = new NpgsqlConnection(restricted))
            {
                await conn.OpenAsync();
                await ExecAsync(
                    conn,
                    "SELECT set_config('app.tenant_id', @t, false)",
                    ("t", tenantA.ToString("D"))
                );
                var ex = await Assert.ThrowsAsync<PostgresException>(() =>
                    ExecAsync(
                        conn,
                        "INSERT INTO \"WorkRequests\" (\"Id\",\"TenantId\",\"ProjectId\",\"Title\",\"Description\",\"Status\",\"CreatedUtc\",\"UpdatedUtc\") "
                            + "VALUES (@id,@t,@p,'x','d','Queued',now(),now())",
                        ("id", Guid.NewGuid()),
                        ("t", tenantB),
                        ("p", DefaultIds.ProjectIdFor(tenantB))
                    )
                );
                Assert.Equal("42501", ex.SqlState);
                var approvalWrite = await Assert.ThrowsAsync<PostgresException>(() =>
                    ExecAsync(
                        conn,
                        "UPDATE \"ApprovalRequests\" SET \"TenantId\" = @t",
                        ("t", tenantB)
                    )
                );
                Assert.Equal("42501", approvalWrite.SqlState);
            }

            // 4) Ngữ cảnh hệ thống (bypass) thấy tất cả.
            await using (
                var db = AppDbContextFactoryWith(
                    restricted,
                    system,
                    new TenantSessionInterceptor(system, rlsOn)
                )
            )
                Assert.Equal(4, await db.WorkRequests.IgnoreQueryFilters().CountAsync());

            // 5) Tắt bằng cấu hình: gỡ policy → role bị hạn chế thấy lại mọi dòng.
            await using (var adminCtx = AppDbContextFactoryWith(pg.ConnectionString, system))
                await RowLevelSecurityInstaller.ApplyAsync(adminCtx, enable: false);
            await using (var conn = new NpgsqlConnection(restricted))
            {
                await conn.OpenAsync();
                Assert.Equal(4, await ScalarAsync(conn, "SELECT count(*) FROM \"WorkRequests\""));
            }
        }
        finally
        {
            await pg.DisposeAsync(); // xoá database trước để role không còn phụ thuộc
            NpgsqlConnection.ClearAllPools();
            var baseCs = Environment.GetEnvironmentVariable(Env)!;
            await using var admin = new NpgsqlConnection(baseCs);
            await admin.OpenAsync();
            await ExecAsync(admin, $"DROP ROLE IF EXISTS \"{role}\"");
        }
    }
}
