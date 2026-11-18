using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Persistence;

/// <summary>Cờ Database:AutoMigrate (plan 016): mặc định tắt, bật chỉ ngoài Production.</summary>
public class AutoMigrateTests
{
    private static IConfiguration Config(string? autoMigrate) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                autoMigrate is null
                    ? new Dictionary<string, string?>()
                    : new Dictionary<string, string?>
                    {
                        [DatabaseMigrationExtensions.AutoMigrateKey] = autoMigrate,
                    }
            )
            .Build();

    private static ServiceProvider Services(string? autoMigrate, string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Config(autoMigrate));
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    [InlineData("Production")]
    public void Mac_dinh_tat_o_moi_moi_truong(string env) =>
        Assert.False(DatabaseMigrationExtensions.ShouldAutoMigrate(Config(null), env));

    [Theory]
    [InlineData("false")]
    [InlineData("False")]
    public void Tat_ro_rang_thi_khong_migrate_ke_ca_o_Production(string value) =>
        Assert.False(DatabaseMigrationExtensions.ShouldAutoMigrate(Config(value), "Production"));

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    public void Bat_thi_migrate_ngoai_Production(string env) =>
        Assert.True(DatabaseMigrationExtensions.ShouldAutoMigrate(Config("true"), env));

    [Theory]
    [InlineData("Production")]
    [InlineData("production")]
    [InlineData("PRODUCTION")]
    public void Bat_o_Production_bi_tu_choi(string env)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            DatabaseMigrationExtensions.ShouldAutoMigrate(Config("true"), env)
        );
        Assert.Contains("hrm-migrate", ex.Message);
    }

    [Fact]
    public async Task Co_tat_thi_khoi_dong_khong_cham_vao_database()
    {
        // Cổng 1 không có ai nghe: nếu code cố kết nối thì ném lỗi.
        await using var sp = Services(
            null,
            "Host=127.0.0.1;Port=1;Database=x;Username=u;Timeout=2;Pooling=false"
        );
        await sp.ApplyAutoMigrationsIfEnabledAsync("Development");
    }

    [Fact]
    public async Task Co_bat_o_Production_nem_loi_truoc_khi_cham_database()
    {
        await using var sp = Services(
            "true",
            "Host=127.0.0.1;Port=1;Database=x;Username=u;Timeout=2;Pooling=false"
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sp.ApplyAutoMigrationsIfEnabledAsync("Production")
        );
    }

    [Fact]
    public async Task Co_bat_o_Development_thuc_su_thu_ket_noi_de_migrate()
    {
        // DB không tồn tại ở cổng 1 → phải lỗi kết nối (chứng minh đã đi vào nhánh migrate, không bị bỏ qua).
        await using var sp = Services(
            "true",
            "Host=127.0.0.1;Port=1;Database=x;Username=u;Timeout=2;Pooling=false"
        );
        var ex = await Record.ExceptionAsync(() =>
            sp.ApplyAutoMigrationsIfEnabledAsync("Development")
        );
        Assert.NotNull(ex);
        Assert.IsNotType<InvalidOperationException>(ex);
    }
}
