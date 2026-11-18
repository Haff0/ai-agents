using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// Công cụ vận hành cho hàng chờ xử lý tay (DLQ, mặc định queue <c>work.dlq</c>): xem lý do, phát lại, loại bỏ.
/// Yêu cầu scope <c>admin</c>. Phát lại đưa WorkRequest Failed về Queued và phát sự kiện mới qua Outbox.
/// </summary>
[ApiController]
[Route("api/admin/dlq")]
[Authorize(Policy = Scopes.Admin)]
public sealed class AdminDlqController : ControllerBase
{
    private readonly DeadLetterAdminHandler _handler;

    public AdminDlqController(DeadLetterAdminHandler handler) => _handler = handler;

    /// <summary>Liệt kê message trong DLQ (không làm mất message).</summary>
    [HttpGet]
    public Task<IActionResult> List([FromQuery] int max = 50, CancellationToken ct = default) =>
        GuardAsync(async () => Ok(await _handler.ListAsync(max, ct)));

    /// <summary>Phát lại một message theo MessageId.</summary>
    [HttpPost("{messageId}/replay")]
    public Task<IActionResult> Replay(string messageId, CancellationToken ct) =>
        GuardAsync(async () =>
        {
            var result = await _handler.ReplayAsync(messageId, HttpContext.TraceIdentifier, ct);
            return result.Outcome switch
            {
                ReplayOutcome.Replayed => Accepted(result),
                ReplayOutcome.NotFound => NotFound(),
                _ => Problem(
                    statusCode: 409,
                    title: "Message không phát lại được",
                    detail: result.Detail
                ),
            };
        });

    /// <summary>Phát lại tối đa <c>max</c> message; trả về kết quả từng message.</summary>
    [HttpPost("replay")]
    public Task<IActionResult> ReplayAll(
        [FromQuery] int max = 50,
        CancellationToken ct = default
    ) =>
        GuardAsync(async () =>
            Ok(await _handler.ReplayAllAsync(max, HttpContext.TraceIdentifier, ct))
        );

    /// <summary>Loại message khỏi DLQ mà không phát lại.</summary>
    [HttpDelete("{messageId}")]
    public Task<IActionResult> Discard(string messageId, CancellationToken ct) =>
        GuardAsync(async () =>
            await _handler.DiscardAsync(messageId, ct) ? NoContent() : NotFound()
        );

    private async Task<IActionResult> GuardAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (DeadLetterQueueUnavailableException ex)
        {
            return Problem(statusCode: 503, title: "Không truy cập được DLQ", detail: ex.Message);
        }
    }
}
