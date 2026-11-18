using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Audit;
using Hrm.Domain.Audit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// Đọc nhật ký kiểm toán (plan 025). Chỉ đọc: không có endpoint nào sửa/xoá. Yêu cầu scope <c>admin</c>; mỗi người gọi chỉ
/// thấy audit của tenant mình (lọc ở tầng persistence). Phân trang theo con trỏ <c>nextCursor</c> (bảng chỉ-thêm có thể rất lớn).
/// </summary>
[ApiController]
[Route("api/audit")]
[Authorize(Policy = Scopes.Admin)]
public sealed class AuditController : ControllerBase
{
    private readonly IAuditLog _audit;

    public AuditController(IAuditLog audit) => _audit = audit;

    /// <param name="actor">Lọc theo ActorId (tên API key hoặc định danh Worker).</param>
    /// <param name="action">Tên hành động chính xác, hoặc tiền tố kết thúc bằng <c>*</c> (vd. <c>run.*</c>).</param>
    /// <param name="from">Từ thời điểm này (bao gồm), ISO 8601.</param>
    /// <param name="to">Đến thời điểm này (không bao gồm), ISO 8601.</param>
    /// <param name="cursor">Giá trị <c>nextCursor</c> của trang trước.</param>
    /// <param name="order"><c>desc</c> (mặc định, mới nhất trước) hoặc <c>asc</c>.</param>
    [HttpGet]
    public async Task<IActionResult> Query(
        [FromQuery] string? actor,
        [FromQuery] string? action,
        [FromQuery] string? targetType,
        [FromQuery] string? targetId,
        [FromQuery] AuditOutcome? outcome,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int take = AuditQuery.DefaultTake,
        [FromQuery] string? cursor = null,
        [FromQuery] string order = "desc",
        CancellationToken ct = default
    )
    {
        var pages =
            HttpContext.RequestServices.GetRequiredService<Hrm.Api.Contract.CursorPagination>();
        Hrm.Api.Contract.CursorSession? session = null;
        if (Hrm.Api.Contract.LegacyRouteHeadersMiddleware.IsV1(Request))
        {
            session = pages.Read(HttpContext, native: true);
            take = session.Limit;
            cursor = session.NativeCursor;
        }
        if (take is < 1 or > AuditQuery.MaxTake)
            return Problem(
                statusCode: 400,
                title: $"take must be between 1 and {AuditQuery.MaxTake}."
            );
        if (from is { } f && to is { } t && f >= t)
            return Problem(statusCode: 400, title: "from must be earlier than to.");

        var ascending = string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase);
        if (!ascending && !string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase))
            return Problem(statusCode: 400, title: "order must be 'asc' or 'desc'.");

        try
        {
            var page = await _audit.QueryAsync(
                new AuditQuery(
                    ActorId: actor,
                    Action: action,
                    TargetType: targetType,
                    TargetId: targetId,
                    Outcome: outcome,
                    FromUtc: from?.UtcDateTime,
                    ToUtc: session is null ? to?.UtcDateTime
                        : to is { } upper && upper.UtcDateTime < session.SnapshotUtc
                            ? upper.UtcDateTime
                        : session.SnapshotUtc,
                    Take: take,
                    Cursor: cursor,
                    Ascending: ascending
                ),
                ct
            );
            return session is null
                ? Ok(page)
                : Ok(
                    new Hrm.Contracts.Api.PagedResult<AuditEntryDto>(
                        page.Items,
                        page.NextCursor is null
                            ? null
                            : pages.Encode(session with { NativeCursor = page.NextCursor })
                    )
                );
        }
        catch (InvalidAuditCursorException)
        {
            return Problem(statusCode: 400, title: "cursor is not valid.");
        }
    }
}
