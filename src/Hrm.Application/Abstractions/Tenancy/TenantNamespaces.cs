using Hrm.Domain.Tenancy;

namespace Hrm.Application.Abstractions.Tenancy;

/// <summary>Tên scope API key mà tầng Application cần biết (suy ra quyền ngầm trên project mặc định).</summary>
public static class ApiScopes
{
    public const string WorkWrite = "work:write";
    public const string WorkRead = "work:read";
    public const string SearchRead = "search:read";
    public const string ProjectRead = "project:read";
    public const string ProjectWrite = "project:write";
    public const string NotificationRead = "notification:read";
    public const string NotificationWrite = "notification:write";
}

/// <summary>
/// Namespace theo tenant+project cho tài nguyên dùng chung vật lý (thư mục workspace, collection Qdrant, tên nhánh) để
/// hai project không đụng nhau. Tenant+project mặc định giữ nguyên tên cũ nên dữ liệu/chỉ mục có trước plan 015 vẫn dùng được.
/// </summary>
public static class TenantNamespaces
{
    public static bool IsDefault(Guid tenantId, Guid projectId) =>
        tenantId == DefaultIds.TenantId && projectId == DefaultIds.ProjectId;

    /// <summary>Tên collection Qdrant: <c>csharp_code</c> cho mặc định, <c>csharp_code__&lt;tenant&gt;__&lt;project&gt;</c> cho còn lại.</summary>
    public static string Collection(string baseName, Guid tenantId, Guid projectId) =>
        IsDefault(tenantId, projectId) ? baseName : $"{baseName}__{tenantId:N}__{projectId:N}";

    /// <summary>Đoạn thư mục workspace (null cho mặc định). Chỉ gồm [0-9a-f-], an toàn để ghép đường dẫn.</summary>
    public static string? WorkspaceSegment(Guid tenantId, Guid projectId) =>
        IsDefault(tenantId, projectId)
            ? null
            : $"{tenantId.ToString("N")[..16]}-{projectId.ToString("N")[..16]}";

    /// <summary>Nhánh AI tạo ra: <c>ai/&lt;requestId&gt;</c> cho project mặc định, <c>ai/&lt;project8&gt;/&lt;requestId&gt;</c> cho còn lại.</summary>
    public static string BranchName(Guid projectId, Guid tenantId, Guid workRequestId, int attempt)
    {
        var suffix = attempt <= 1 ? workRequestId.ToString("D") : $"{workRequestId:D}-{attempt}";
        return IsDefault(tenantId, projectId)
            ? $"ai/{suffix}"
            : $"ai/{projectId.ToString("N")[..8]}/{suffix}";
    }
}
