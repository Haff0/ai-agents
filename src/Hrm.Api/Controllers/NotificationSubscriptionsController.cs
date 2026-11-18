using System.ComponentModel.DataAnnotations;
using Hrm.Api.Auth;
using Hrm.Application.Features.Notifications;
using Hrm.Domain.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// Đăng ký nhận thông báo gửi ra ngoài (webhook có chữ ký HMAC, Slack, Teams; plan 020). Scope API key
/// (<c>notification:read|write</c>) là cổng thô; vai trò trong project được kiểm tra chi tiết ở <see cref="NotificationSubscriptionService"/>.
/// </summary>
[ApiController]
[Route("api/notification-subscriptions")]
public sealed class NotificationSubscriptionsController : ControllerBase
{
    /// <summary>Mã máy đọc được trong ProblemDetails.extensions.code khi vượt giới hạn số subscription.</summary>
    public const string LimitExceededCode = "SubscriptionLimitExceeded";

    private readonly NotificationSubscriptionService _service;

    public NotificationSubscriptionsController(NotificationSubscriptionService service) =>
        _service = service;

    /// <summary>Tạo subscription. Với kênh Webhook, secret ký HMAC chỉ xuất hiện trong phản hồi này và không lấy lại được.</summary>
    [HttpPost]
    [Authorize(Policy = Scopes.NotificationWrite)]
    public async Task<IActionResult> Create(
        [FromBody] NotificationSubscriptionRequest request,
        CancellationToken ct
    )
    {
        var result = await _service.CreateAsync(
            new CreateSubscriptionInput(
                request.Kind ?? NotificationChannelKind.Webhook,
                request.Url,
                request.EventTypes,
                request.ProjectId,
                request.Name
            ),
            ct
        );

        if (!result.IsSuccess)
            return Map(result);

        var created = result.Value!;
        Response.Headers.CacheControl = "no-store"; // phản hồi chứa secret
        var body = new NotificationSubscriptionCreatedResponse(
            created.Subscription.Id,
            created.Subscription.Kind,
            created.Subscription.UrlHost,
            created.Subscription.EventTypes,
            created.Subscription.ProjectId,
            created.Subscription.Name,
            created.Subscription.CreatedUtc,
            created.Subscription.CreatedBy,
            created.Secret
        );
        return CreatedAtAction(nameof(GetById), new { id = created.Subscription.Id }, body);
    }

    [HttpGet]
    [Authorize(Policy = Scopes.NotificationRead)]
    public async Task<IActionResult> List([FromQuery] Guid? projectId, CancellationToken ct) =>
        Map(await _service.ListAsync(projectId, ct));

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Scopes.NotificationRead)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        Map(await _service.GetAsync(id, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Scopes.NotificationWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        Map(await _service.DeleteAsync(id, ct));

    /// <summary>Nhật ký các lần gửi của subscription (mới nhất trước), lọc theo trạng thái.</summary>
    [HttpGet("{id:guid}/deliveries")]
    [Authorize(Policy = Scopes.NotificationRead)]
    public async Task<IActionResult> ListDeliveries(
        Guid id,
        [FromQuery] NotificationDeliveryStatus? status,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 20,
        CancellationToken ct = default
    )
    {
        if (Hrm.Api.Contract.LegacyRouteHeadersMiddleware.IsV1(Request))
        {
            var pages =
                HttpContext.RequestServices.GetRequiredService<Hrm.Api.Contract.CursorPagination>();
            var page = pages.Read(HttpContext);
            var result = await _service.ListDeliveriesCursorAsync(id, status, page.Position, ct);
            return !result.IsSuccess
                ? Map(result)
                : Ok(pages.Page(result.Value!, page, d => d.CreatedUtc, d => d.Id));
        }
        return Map(await _service.ListDeliveriesAsync(id, status, skip, take, ct));
    }

    /// <summary>Gửi lại một lần gửi đã vào dead-letter (đếm lại số lần thử).</summary>
    [HttpPost("{id:guid}/deliveries/{deliveryId:guid}/redeliver")]
    [Authorize(Policy = Scopes.NotificationWrite)]
    public async Task<IActionResult> Redeliver(Guid id, Guid deliveryId, CancellationToken ct) =>
        Map(await _service.RedeliverAsync(id, deliveryId, ct));

    private IActionResult Map<T>(SubscriptionResult<T> r) =>
        r.Outcome switch
        {
            SubscriptionOutcome.Ok => Ok(r.Value),
            SubscriptionOutcome.NoContent => NoContent(),
            SubscriptionOutcome.NotFound => NotFound(),
            SubscriptionOutcome.Forbidden => Problem(
                statusCode: 403,
                title: "Forbidden",
                detail: r.Error
            ),
            SubscriptionOutcome.Conflict => Problem(
                statusCode: 409,
                title: "Conflict",
                detail: r.Error
            ),
            SubscriptionOutcome.LimitExceeded => LimitExceeded(r.Error),
            SubscriptionOutcome.NotConfigured => Problem(
                statusCode: 503,
                title: "Notifications are not configured",
                detail: r.Error
            ),
            _ => Problem(
                statusCode: 400,
                title: "Invalid notification subscription",
                detail: string.Join(" ", r.Errors ?? new[] { r.Error ?? "Invalid request." })
            ),
        };

    private IActionResult LimitExceeded(string? detail)
    {
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = StatusCodes.Status409Conflict,
            Title = "Subscription limit reached",
            Detail = detail,
        };
        problem.Extensions["code"] = LimitExceededCode;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }
}

/// <param name="Kind">Webhook (mặc định) | Slack | Teams.</param>
/// <param name="Url">https tới receiver; với Slack/Teams là URL incoming webhook (được mã hoá khi lưu, không trả lại).</param>
/// <param name="EventTypes">Bỏ trống = WorkRequestCompleted, WorkRequestFailed, WorkRequestCancelled.</param>
/// <param name="ProjectId">Bỏ trống = mọi project của tenant (cần quyền maintainer trên tất cả).</param>
public sealed record NotificationSubscriptionRequest(
    NotificationChannelKind? Kind,
    [Required, StringLength(2000)] string Url,
    string[]? EventTypes = null,
    Guid? ProjectId = null,
    [StringLength(100)] string? Name = null
);

public sealed record NotificationSubscriptionCreatedResponse(
    Guid Id,
    string Kind,
    string UrlHost,
    IReadOnlyList<string> EventTypes,
    Guid? ProjectId,
    string? Name,
    DateTime CreatedUtc,
    string CreatedBy,
    string? Secret
);
