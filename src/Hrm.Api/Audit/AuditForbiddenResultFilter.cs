using Microsoft.AspNetCore.Mvc.Filters;

namespace Hrm.Api.Audit;

/// <summary>
/// Ghi audit cho 403 do chính controller trả về (plan 025): đủ scope nhưng vai trò trong project không cho phép hành động.
/// Kiểm tra theo mã trạng thái cuối nên bao phủ cả <c>Problem(403)</c> lẫn endpoint tự đặt <c>Response.StatusCode</c> (SSE).
/// 403 do thiếu scope đã được <see cref="AuditAuthorizationResultHandler"/> ghi và không bao giờ tới MVC nên không bị ghi hai lần.
/// </summary>
public sealed class AuditForbiddenResultFilter : IAsyncAlwaysRunResultFilter
{
    private readonly DeniedRequestAuditor _auditor;

    public AuditForbiddenResultFilter(DeniedRequestAuditor auditor) => _auditor = auditor;

    public async Task OnResultExecutionAsync(
        ResultExecutingContext context,
        ResultExecutionDelegate next
    )
    {
        var executed = await next();
        if (
            !executed.Canceled
            && context.HttpContext.Response.StatusCode == StatusCodes.Status403Forbidden
        )
            await _auditor.RecordAsync(
                context.HttpContext,
                DeniedRequestAuditor.ReasonRole,
                StatusCodes.Status403Forbidden
            );
    }
}
