using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Hrm.Api.Audit;

/// <summary>
/// Bọc xử lý kết quả của middleware phân quyền mặc định để ghi audit khi request bị từ chối ở cổng chính sách (plan 025):
/// 401 (chưa xác thực / key sai) và 403 (thiếu scope). Hai trường hợp này diễn ra TRƯỚC MVC nên action filter không thấy được.
/// Phản hồi cho client giữ nguyên: sau khi ghi vẫn giao cho handler mặc định.
/// </summary>
public sealed class AuditAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();
    private readonly DeniedRequestAuditor _auditor;

    public AuditAuthorizationResultHandler(DeniedRequestAuditor auditor) => _auditor = auditor;

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult
    )
    {
        if (authorizeResult.Challenged)
            await _auditor.RecordAsync(
                context,
                DeniedRequestAuditor.ReasonUnauthenticated,
                StatusCodes.Status401Unauthorized
            );
        else if (authorizeResult.Forbidden)
            await _auditor.RecordAsync(
                context,
                DeniedRequestAuditor.ReasonInsufficientScope,
                StatusCodes.Status403Forbidden
            );

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
