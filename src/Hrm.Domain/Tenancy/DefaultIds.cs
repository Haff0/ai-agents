using System.Security.Cryptography;
using System.Text;

namespace Hrm.Domain.Tenancy;

/// <summary>
/// ID cố định của tenant/project mặc định. Dữ liệu có trước plan 015 (và client chưa gửi projectId) thuộc về cặp này,
/// nên migration có thể dùng chúng làm giá trị mặc định của cột mới mà không cần backfill thủ công.
/// </summary>
public static class DefaultIds
{
    public static readonly Guid TenantId = new("00000000-0000-0000-0000-000000000001");
    public static readonly Guid ProjectId = new("00000000-0000-0000-0000-0000000000a1");

    public const string TenantName = "Default";
    public const string ProjectName = "Default";

    /// <summary>Mốc thời gian cố định của bản ghi seed trong migration (seed phải tất định giữa các lần sinh migration).</summary>
    public static readonly DateTime SeedUtc = new(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// ID project mặc định của một tenant. Tất định (không ngẫu nhiên) để hai tiến trình cùng cấp phát tenant
    /// mới sẽ đụng khoá chính thay vì tạo hai project mặc định.
    /// </summary>
    public static Guid ProjectIdFor(Guid tenantId)
    {
        if (tenantId == TenantId)
            return ProjectId;
        var hash = SHA256.HashData(
            Encoding.UTF8.GetBytes("hrm:default-project:" + tenantId.ToString("N"))
        );
        var bytes = new byte[16];
        Array.Copy(hash, bytes, 16);
        return new Guid(bytes);
    }
}
