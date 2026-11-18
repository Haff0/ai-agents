using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Infrastructure.Persistence;

/// <summary>
/// Factory chỉ dùng lúc thiết kế: <c>dotnet ef migrations add/script/bundle/has-pending-model-changes</c> và
/// <c>dotnet ef database update</c> dựng được <see cref="AppDbContext"/> mà không cần khởi động host (Api/Worker).
/// Chuỗi kết nối lấy từ biến môi trường <c>ConnectionStrings__Default</c> (cùng tên biến mà docker-compose truyền cho Api/Worker).
/// </summary>
public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public const string ConnectionStringEnv = "ConnectionStrings__Default";

    /// <summary>
    /// Dự phòng cho lệnh KHÔNG cần kết nối (<c>migrations add</c>, <c>migrations script</c>, <c>has-pending-model-changes</c>)
    /// để dev/CI/agent không phải có Postgres hay đặt biến môi trường. Cố ý không có mật khẩu:
    /// lệnh cần DB thật (<c>database update</c>, bundle) mà quên đặt biến sẽ lỗi xác thực thay vì chạm nhầm một DB nào đó.
    /// </summary>
    public const string OfflinePlaceholderConnectionString =
        "Host=localhost;Database=hrm_design_time;Username=design_time_only";

    public AppDbContext CreateDbContext(string[] args) =>
        Create(Environment.GetEnvironmentVariable(ConnectionStringEnv));

    /// <summary>Dựng context từ chuỗi kết nối (null/rỗng → chuỗi dự phòng offline). Tách ra để test không phải đụng biến môi trường.</summary>
    public static AppDbContext Create(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            connectionString = OfflinePlaceholderConnectionString;

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new AppDbContext(options);
    }
}
