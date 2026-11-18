using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Persistence;

/// <summary>
/// Cờ <c>Database:AutoMigrate</c> (mặc định <c>false</c>): cho phép Api/Worker tự áp migration lúc khởi động.
/// Chỉ để tiện chạy dev; môi trường thật áp migration bằng job <c>hrm-migrate</c> (migration bundle) chạy trước Api/Worker.
/// </summary>
public static class DatabaseMigrationExtensions
{
    public const string AutoMigrateKey = "Database:AutoMigrate";

    /// <summary>
    /// Quyết định có tự migrate hay không. Bật cờ ở Production bị từ chối bằng ngoại lệ (fail-fast) thay vì lặng lẽ bỏ qua
    /// hoặc lặng lẽ chạy: nhiều bản sao Api/Worker cùng migrate một lúc trên DB thật là cách hỏng schema.
    /// </summary>
    public static bool ShouldAutoMigrate(IConfiguration configuration, string environmentName)
    {
        if (!configuration.GetValue<bool>(AutoMigrateKey))
            return false;

        if (string.Equals(environmentName, "Production", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"{AutoMigrateKey}=true bị từ chối ở môi trường Production. Áp migration bằng service `hrm-migrate` "
                    + "(migration bundle) trước khi chạy Api/Worker, xem README mục \"Quản lý schema DB\"."
            );

        return true;
    }

    /// <summary>
    /// Gọi một lần khi khởi động, sau <c>Build()</c>. Không làm gì nếu <c>Database:AutoMigrate</c> tắt.
    /// Khi bật, chỉ nên có MỘT tiến trình tự migrate (ví dụ chỉ Api); EF Core 8 chưa khoá khi nhiều tiến trình cùng migrate.
    /// </summary>
    public static async Task ApplyAutoMigrationsIfEnabledAsync(
        this IServiceProvider services,
        string environmentName,
        CancellationToken ct = default
    )
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        if (!ShouldAutoMigrate(configuration, environmentName))
            return;

        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Hrm.Database");
        using var scope = services.CreateScope();
        // Migration là thao tác quản trị: chạy ở chế độ hệ thống để bỏ qua RLS nếu đang bật (plan 015).
        scope
            .ServiceProvider.GetService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>()
            ?.SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        if (pending.Count == 0)
        {
            logger.LogInformation(
                "Database:AutoMigrate bật: schema đã cập nhật, không có migration chờ."
            );
            return;
        }

        logger.LogWarning(
            "Database:AutoMigrate bật (chỉ dành cho dev): áp {Count} migration: {Migrations}",
            pending.Count,
            string.Join(", ", pending)
        );
        await db.Database.MigrateAsync(ct);
    }
}
