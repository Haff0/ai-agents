using Hrm.Application.Abstractions.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Persistence.Rls;

public static class RowLevelSecurityInstaller
{
    /// <summary>Áp (<paramref name="enable"/>=true) hoặc gỡ policy RLS bằng script idempotent. Chỉ Postgres.</summary>
    public static async Task ApplyAsync(
        AppDbContext db,
        bool enable,
        CancellationToken ct = default
    )
    {
        if (!db.Database.IsNpgsql())
            throw new InvalidOperationException("Row-Level Security chỉ hỗ trợ Postgres.");

        var script = enable
            ? RowLevelSecuritySql.EnableScript()
            : RowLevelSecuritySql.DisableScript();
        await db.Database.ExecuteSqlRawAsync(script, ct);
    }

    /// <summary>
    /// Gọi một lần lúc khởi động (sau migrate). Không làm gì nếu <c>Tenancy:RowLevelSecurity:ApplyOnStartup</c> tắt (mặc định):
    /// production áp policy bằng ops/migration có kiểm soát chứ không phải lúc app khởi động.
    /// Khi bật, <c>Enabled</c> quyết định áp hay gỡ policy; chỉ bật ở MỘT tiến trình (thường là Api).
    /// </summary>
    public static async Task ApplyOnStartupIfConfiguredAsync(
        this IServiceProvider services,
        CancellationToken ct = default
    )
    {
        var options = services
            .GetRequiredService<IOptions<TenancyOptions>>()
            .Value.RowLevelSecurity;
        if (!options.ApplyOnStartup)
            return;

        var logger = services
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("Hrm.RowLevelSecurity");
        using var scope = services.CreateScope();
        // Gỡ/áp policy là thao tác quản trị: chạy ở chế độ hệ thống để không phụ thuộc tenant nào.
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await ApplyAsync(db, options.Enabled, ct);
        logger.LogWarning(
            "Row-Level Security {State} lúc khởi động (Tenancy:RowLevelSecurity:ApplyOnStartup).",
            options.Enabled ? "ĐÃ BẬT" : "ĐÃ TẮT"
        );
    }
}
