using System.Security.Claims;
using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Tenancy;

namespace Hrm.Api.Tenancy;

/// <summary>
/// Dựng ITenantContext từ danh tính đã xác thực (claim tenant_id của API key). Phải đứng sau UseAuthentication.
/// Request không xác thực giữ context rỗng: mọi truy vấn trả rỗng (fail-closed). Không đụng DB ở đây;
/// tenant/project mặc định được tạo lười khi cần (ProjectRepository).
/// </summary>
public sealed class TenantContextMiddleware
{
    private readonly RequestDelegate _next;

    public TenantContextMiddleware(RequestDelegate next) => _next = next;

    public Task InvokeAsync(HttpContext http, ITenantContextAccessor accessor)
    {
        var user = http.User;
        if (
            user.Identity?.IsAuthenticated == true
            && Guid.TryParse(
                user.FindFirstValue(ApiKeyAuthenticationHandler.TenantClaim),
                out var tenantId
            )
            && tenantId != Guid.Empty
        )
        {
            accessor.SetTenant(
                tenantId,
                user.FindFirstValue(ClaimTypes.Name),
                user.FindAll(ApiKeyAuthenticationHandler.ScopeClaim).Select(c => c.Value)
            );
        }

        return _next(http);
    }
}
