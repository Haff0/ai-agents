using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Tenancy;

/// <summary>Plan 015 phase 6 (không cần Postgres): script RLS, giá trị phiên kết nối và việc cắm interceptor.</summary>
public class RowLevelSecurityTests
{
    [Fact]
    public void EnableScript_CoversEveryTenantTable_WithForcedFailClosedPolicies()
    {
        var script = RowLevelSecuritySql.EnableScript();

        foreach (
            var table in new[]
            {
                "WorkRequests",
                "AgentRuns",
                "Projects",
                "ProjectMembers",
                "Tenants",
            }
        )
        {
            Assert.Contains($"ALTER TABLE \"{table}\" ENABLE ROW LEVEL SECURITY;", script);
            Assert.Contains($"ALTER TABLE \"{table}\" FORCE ROW LEVEL SECURITY;", script);
            Assert.Contains($"DROP POLICY IF EXISTS hrm_tenant_isolation ON \"{table}\";", script);
            Assert.Contains($"CREATE POLICY hrm_tenant_isolation ON \"{table}\"", script);
        }

        // Cột tenant đúng bảng; thiếu biến phiên → NULL → không thấy dòng nào.
        Assert.Contains(
            "\"TenantId\" = NULLIF(current_setting('app.tenant_id', true), '')::uuid",
            script
        );
        Assert.Contains(
            "\"Id\" = NULLIF(current_setting('app.tenant_id', true), '')::uuid",
            script
        );
        Assert.Contains("current_setting('app.bypass_rls', true) = 'on'", script);
        // Cả đọc (USING) lẫn ghi (WITH CHECK) đều bị ràng buộc.
        Assert.Equal(RowLevelSecuritySql.Tables.Count, CountOf(script, " USING ("));
        Assert.Equal(RowLevelSecuritySql.Tables.Count, CountOf(script, " WITH CHECK ("));
    }

    [Fact]
    public void EnableScript_CanSkipForce_AndDisableScriptRevertsEverything()
    {
        Assert.DoesNotContain(
            "FORCE ROW LEVEL SECURITY",
            RowLevelSecuritySql.EnableScript(force: false)
        );

        var off = RowLevelSecuritySql.DisableScript();
        foreach (var (table, _) in RowLevelSecuritySql.Tables)
        {
            Assert.Contains($"DROP POLICY IF EXISTS hrm_tenant_isolation ON \"{table}\";", off);
            Assert.Contains($"ALTER TABLE \"{table}\" NO FORCE ROW LEVEL SECURITY;", off);
            Assert.Contains($"ALTER TABLE \"{table}\" DISABLE ROW LEVEL SECURITY;", off);
        }
    }

    [Fact]
    public void TablesInScript_MatchTheEfModel()
    {
        // Model Npgsql (offline) mới có tên bảng quan hệ đầy đủ.
        using var db = AppDbContextFactory.Create(null);
        foreach (var (table, column) in RowLevelSecuritySql.Tables)
        {
            var entity = db.Model.GetEntityTypes().Single(e => e.GetTableName() == table);
            Assert.NotNull(entity.FindProperty(column));
        }

        // Mọi thực thể có tenant đều có trong danh sách RLS (thêm bảng tenant mới mà quên RLS → test đỏ).
        var tenantScoped = db
            .Model.GetEntityTypes()
            .Where(e =>
                typeof(Hrm.Domain.Tenancy.ITenantScoped).IsAssignableFrom(e.ClrType)
                || e.ClrType == typeof(Hrm.Domain.Tenancy.Tenant)
            )
            .Select(e => e.GetTableName()!)
            .ToHashSet();
        Assert.Equal(
            tenantScoped.OrderBy(x => x),
            RowLevelSecuritySql.Tables.Select(t => t.Table).OrderBy(x => x)
        );
    }

    [Fact]
    public void SessionValues_FollowTheTenantContext()
    {
        var tenant = Guid.NewGuid();
        var ctx = new AmbientTenantContext();

        Assert.Equal((string.Empty, "off"), TenantSessionInterceptor.SessionValues(ctx)); // chưa có tenant → rỗng, fail-closed

        ctx.SetTenant(tenant, "alice");
        Assert.Equal((tenant.ToString("D"), "off"), TenantSessionInterceptor.SessionValues(ctx));

        ctx.SetSystem();
        Assert.Equal((string.Empty, "on"), TenantSessionInterceptor.SessionValues(ctx)); // bypass chỉ cho ngữ cảnh hệ thống
    }

    [Fact]
    public void Interceptor_IsInertWhenDisabled_AndTouchesTheConnectionWhenEnabled()
    {
        var ctx = new AmbientTenantContext();
        var off = new TenantSessionInterceptor(ctx, Options.Create(new TenancyOptions()));
        off.ConnectionOpened(null!, null!); // tắt: không đụng tới kết nối

        var on = new TenantSessionInterceptor(
            ctx,
            Options.Create(new TenancyOptions { RowLevelSecurity = { Enabled = true } })
        );
        Assert.Throws<NullReferenceException>(() => on.ConnectionOpened(null!, null!));
    }

    [Fact]
    public void AddInfrastructure_AttachesTheTenantSessionInterceptorToTheDbContext()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] =
                        "Host=localhost;Database=hrm;Username=u;Password=p",
                    ["Tenancy:RowLevelSecurity:Enabled"] = "true",
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddInfrastructure(config);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var core = db.GetService<IDbContextOptions>()
            .FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>();
        Assert.NotNull(core);
        Assert.Contains(core!.Interceptors!, i => i is TenantSessionInterceptor);

        var opts = scope.ServiceProvider.GetRequiredService<IOptions<TenancyOptions>>().Value;
        Assert.True(opts.RowLevelSecurity.Enabled);
        Assert.False(opts.RowLevelSecurity.ApplyOnStartup); // mặc định: không tự áp policy lúc khởi động
    }

    [Fact]
    public async Task ApplyOnStartup_IsNoOpByDefault()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] =
                        "Host=localhost;Database=hrm;Username=u;Password=p",
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddInfrastructure(config);
        using var provider = services.BuildServiceProvider();

        // Không ApplyOnStartup → không mở kết nối (nếu có thì sẽ lỗi vì không có Postgres).
        await provider.ApplyOnStartupIfConfiguredAsync();
    }

    [Fact]
    public async Task ApplyAsync_RejectsNonPostgresProviders()
    {
        using var db = TenancyPersistenceTests.NewDb(Guid.NewGuid().ToString());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RowLevelSecurityInstaller.ApplyAsync(db, enable: true)
        );
    }

    private static int CountOf(string text, string needle)
    {
        var count = 0;
        for (
            var i = text.IndexOf(needle, StringComparison.Ordinal);
            i >= 0;
            i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)
        )
            count++;
        return count;
    }
}
