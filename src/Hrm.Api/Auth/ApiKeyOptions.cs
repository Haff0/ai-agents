namespace Hrm.Api.Auth;

public sealed class ApiKeyOptions
{
    public const string SectionName = "Auth";

    public List<ApiKeyEntry> ApiKeys { get; set; } = new();
}

public sealed class ApiKeyEntry
{
    public string Name { get; set; } = string.Empty;

    /// <summary>SHA-256 của API key, dạng hex.</summary>
    public string KeyHash { get; set; } = string.Empty;

    public string[] Scopes { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Tenant mà key này thuộc về (plan 015). Bỏ trống = tenant mặc định, để cấu hình key có trước plan 015 vẫn chạy nguyên.
    /// Dữ liệu và project của tenant khác hoàn toàn không nhìn thấy được từ key này.
    /// </summary>
    public Guid? TenantId { get; set; }
}

public static class Scopes
{
    public const string MetricsRead = "metrics:read";
    public const string WorkWrite = Hrm.Application.Abstractions.Tenancy.ApiScopes.WorkWrite;
    public const string WorkRead = Hrm.Application.Abstractions.Tenancy.ApiScopes.WorkRead;

    /// <summary>Independent scope for human approvals: creator credentials must not be able to approve.</summary>
    public const string WorkApprove = "work:approve";
    public const string SearchRead = Hrm.Application.Abstractions.Tenancy.ApiScopes.SearchRead;
    public const string ProjectRead = Hrm.Application.Abstractions.Tenancy.ApiScopes.ProjectRead;
    public const string ProjectWrite = Hrm.Application.Abstractions.Tenancy.ApiScopes.ProjectWrite;
    public const string NotificationRead = Hrm.Application
        .Abstractions
        .Tenancy
        .ApiScopes
        .NotificationRead;
    public const string NotificationWrite = Hrm.Application
        .Abstractions
        .Tenancy
        .ApiScopes
        .NotificationWrite;

    /// <summary>Công cụ quản trị vận hành (xem/phát lại DLQ, plan 013). Không cấp cho client thông thường.</summary>
    public const string Admin = "admin";
}
