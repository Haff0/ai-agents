using Hrm.Application.Abstractions.Tenancy;
using Microsoft.Extensions.Options;

namespace Hrm.Api.Tenancy;

/// <summary>Kết quả xác định project của request. <see cref="ProjectId"/> null = dùng project mặc định của tenant.</summary>
public sealed record ProjectScope(Guid? ProjectId, bool Defaulted, string? Error)
{
    public bool IsValid => Error is null;
}

/// <summary>
/// Giai đoạn chuyển tiếp: projectId có thể nằm trên route (<c>/api/projects/{projectId}/...</c>) hoặc header
/// <c>X-Project-Id</c>. Cả hai cùng có thì phải trùng nhau. Thiếu cả hai → project mặc định (kèm cảnh báo),
/// trừ khi <c>Tenancy:RequireProjectId=true</c>.
/// </summary>
public sealed class ProjectScopeResolver
{
    public const string HeaderName = "X-Project-Id";
    public const string WarningHeaderName = "X-Hrm-Warning";

    private readonly TenancyOptions _options;
    private readonly ILogger<ProjectScopeResolver> _logger;

    public ProjectScopeResolver(
        IOptions<TenancyOptions> options,
        ILogger<ProjectScopeResolver> logger
    )
    {
        _options = options.Value;
        _logger = logger;
    }

    /// <param name="defaultWhenMissing">
    /// true (tạo mới): thiếu projectId → project mặc định kèm cảnh báo. false (đọc/liệt kê/thao tác theo id):
    /// thiếu thì không ràng buộc, kết quả <c>ProjectId = null</c> không kèm cảnh báo.
    /// </param>
    public ProjectScope Resolve(
        HttpContext http,
        Guid? routeProjectId,
        bool defaultWhenMissing = true
    )
    {
        Guid? headerProjectId = null;
        if (
            http.Request.Headers.TryGetValue(HeaderName, out var raw)
            && !string.IsNullOrWhiteSpace(raw)
        )
        {
            if (!Guid.TryParse(raw.ToString(), out var parsed) || parsed == Guid.Empty)
                return new ProjectScope(null, false, $"{HeaderName} must be a GUID.");
            headerProjectId = parsed;
        }

        if (routeProjectId is { } r && headerProjectId is { } h && r != h)
            return new ProjectScope(
                null,
                false,
                $"{HeaderName} does not match the projectId in the route."
            );

        var projectId = routeProjectId ?? headerProjectId;
        if (projectId is not null)
            return new ProjectScope(projectId, false, null);
        if (!defaultWhenMissing)
            return new ProjectScope(null, false, null);

        if (_options.RequireProjectId)
            return new ProjectScope(
                null,
                false,
                $"projectId is required (route or {HeaderName} header)."
            );

        _logger.LogWarning(
            "Request {Method} {Path} did not specify a project; using the tenant's default project. Send {Header} or use /api/projects/{{projectId}}/...",
            http.Request.Method,
            http.Request.Path,
            HeaderName
        );
        http.Response.Headers[WarningHeaderName] =
            $"projectId missing; request used the default project (send {HeaderName}).";
        return new ProjectScope(null, true, null);
    }
}
