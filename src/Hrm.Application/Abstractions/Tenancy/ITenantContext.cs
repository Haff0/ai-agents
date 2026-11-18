namespace Hrm.Application.Abstractions.Tenancy;

/// <summary>
/// Danh tính gọi hiện tại (theo scope DI): tenant, chủ thể và scope của API key.
/// Tầng persistence dùng <see cref="TenantId"/> làm global query filter; không có tenant = không thấy dữ liệu nào (fail-closed).
/// </summary>
public interface ITenantContext
{
    Guid? TenantId { get; }

    /// <summary>Tên chủ thể xác thực (vd. tên API key) — khớp <c>ProjectMember.SubjectId</c>.</summary>
    string? SubjectId { get; }

    /// <summary>Scope của API key (work:read, work:write, ...). Dùng để suy ra quyền ngầm trên project mặc định.</summary>
    IReadOnlyCollection<string> Scopes { get; }

    /// <summary>
    /// Chế độ hệ thống: bỏ qua lọc tenant. Chỉ dành cho mã nội bộ tin cậy (khởi tạo mặc định, Worker nhận message cũ chưa có TenantId,
    /// test). Không bao giờ được suy ra từ dữ liệu do client gửi.
    /// </summary>
    bool IsSystem { get; }
}

public interface ITenantContextAccessor : ITenantContext
{
    void SetTenant(Guid tenantId, string? subjectId = null, IEnumerable<string>? scopes = null);
    void SetSystem();
    void Clear();
}

/// <summary>Context theo scope DI: mặc định rỗng (không tenant) cho tới khi middleware API hoặc Worker gán.</summary>
public sealed class AmbientTenantContext : ITenantContextAccessor
{
    private string[] _scopes = Array.Empty<string>();

    public Guid? TenantId { get; private set; }
    public string? SubjectId { get; private set; }
    public IReadOnlyCollection<string> Scopes => _scopes;
    public bool IsSystem { get; private set; }

    public void SetTenant(
        Guid tenantId,
        string? subjectId = null,
        IEnumerable<string>? scopes = null
    )
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        TenantId = tenantId;
        SubjectId = subjectId;
        _scopes = scopes?.ToArray() ?? Array.Empty<string>();
        IsSystem = false;
    }

    public void SetSystem()
    {
        TenantId = null;
        SubjectId = "system";
        _scopes = Array.Empty<string>();
        IsSystem = true;
    }

    public void Clear()
    {
        TenantId = null;
        SubjectId = null;
        _scopes = Array.Empty<string>();
        IsSystem = false;
    }
}

/// <summary>Context bỏ qua lọc tenant, dùng cho constructor tiện lợi của AppDbContext (test) và mã nội bộ.</summary>
public sealed class SystemTenantContext : ITenantContext
{
    public static readonly SystemTenantContext Instance = new();

    private SystemTenantContext() { }

    public Guid? TenantId => null;
    public string? SubjectId => "system";
    public IReadOnlyCollection<string> Scopes => Array.Empty<string>();
    public bool IsSystem => true;
}

public static class TenantContextExtensions
{
    /// <summary>
    /// Dựng context cho Worker từ message: có TenantId → gán tenant đó (mọi truy vấn bị lọc theo tenant, nên message
    /// mang TenantId sai chỉ dẫn tới "không tìm thấy"); message cũ chưa có TenantId (Guid.Empty, được phát hành trước plan 015)
    /// → chế độ hệ thống để vẫn xử lý được request đang nằm trong hàng đợi lúc nâng cấp.
    /// </summary>
    public static void UseMessageTenant(this ITenantContextAccessor accessor, Guid tenantId)
    {
        if (tenantId == Guid.Empty)
            accessor.SetSystem();
        else
            accessor.SetTenant(tenantId, "worker");
    }
}
