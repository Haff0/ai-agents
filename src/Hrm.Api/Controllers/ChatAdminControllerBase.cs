using System.ComponentModel.DataAnnotations;
using Hrm.Api.Auth;
using Hrm.Api.Contract;
using Hrm.Contracts.Api;
using Hrm.Infrastructure.Chat;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>Tenant-scoped Haff administration shared by every chat channel. No platform credentials or conversation text are returned.</summary>
[ApiController]
[Authorize(Policy = Scopes.Admin)]
public abstract class ChatAdminControllerBase(ChatAdminService service, CursorPagination pages)
    : ControllerBase
{
    /// <summary>Feature status and durable queue/Unknown/DLQ counts; integration remains disabled by default.</summary>
    [HttpGet("health")]
    public Task<IActionResult> Health(CancellationToken ct) =>
        Guard(async () => Ok(await service.HealthAsync(ct)));

    [HttpGet("bindings")]
    public Task<IActionResult> List(CancellationToken ct) =>
        Guard(async () =>
        {
            var page = pages.Read(HttpContext);
            var rows = await service.ListAsync(page.Position, ListChannel(), ct);
            return Ok(pages.Page(rows, page, x => x.CreatedUtc, x => x.Id));
        });

    [HttpGet("bindings/{id:guid}")]
    public Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        Guard(async () => Ok(await service.GetAsync(id, ct)));

    /// <summary>Create a paused binding for a server-configured room. First activation has no historical backlog.</summary>
    [HttpPost("bindings")]
    public Task<IActionResult> Create([FromBody] ChatBindingRequest body, CancellationToken ct) =>
        Guard(async () =>
        {
            var result = await service.CreateAsync(
                body.ConnectionId,
                body.RoomId,
                body.RoomKind,
                body.ProjectId,
                ct,
                ResolveChannel(body.Channel)
            );
            return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
        });

    /// <summary>Independently pause/resume new reception and processing/sending. Global configuration still controls enablement.</summary>
    [HttpPatch("bindings/{id:guid}")]
    public Task<IActionResult> Control(
        Guid id,
        [FromBody] ChatControlRequest body,
        CancellationToken ct
    ) =>
        Guard(async () =>
            Ok(await service.ControlAsync(id, body.ReceivePaused, body.SendPaused, ct))
        );

    /// <summary>Pause or resume every binding of one channel; other channels keep running.</summary>
    [HttpPatch("channels/{channel}")]
    public Task<IActionResult> ControlChannel(
        string channel,
        [FromBody] ChatControlRequest body,
        CancellationToken ct
    ) =>
        Guard(async () =>
        {
            if (ForcedChannel is { } forced && forced != channel)
                throw new ChatAdminException(400, "chat.channel_mismatch");
            var updated = await service.ControlChannelAsync(
                channel,
                body.ReceivePaused,
                body.SendPaused,
                ct
            );
            return Ok(new ChatChannelControlResult(updated));
        });

    /// <summary>Chat identities of one HRM subject across channels.</summary>
    [HttpGet("subjects/{subjectId}/grants")]
    public Task<IActionResult> SubjectGrants(string subjectId, CancellationToken ct) =>
        Guard(async () => Ok(await service.SubjectGrantsAsync(subjectId, ct)));

    /// <summary>Disconnect, revoke grants and erase pending content. Delivered Rocket messages require separate platform retention.</summary>
    [HttpPost("bindings/{id:guid}/reconnect")]
    public Task<IActionResult> Reconnect(Guid id, CancellationToken ct) =>
        Guard(async () => Ok(await service.ReconnectAsync(id, ct)));

    [HttpDelete("bindings/{id:guid}")]
    public Task<IActionResult> Disconnect(Guid id, CancellationToken ct) =>
        Guard(async () =>
        {
            await service.DisconnectAsync(id, ct);
            return NoContent();
        });

    [HttpGet("bindings/{id:guid}/grants")]
    public Task<IActionResult> Grants(Guid id, CancellationToken ct) =>
        Guard(async () => Ok(await service.GrantsAsync(id, ct)));

    [HttpPut("bindings/{id:guid}/grants/{userId}")]
    public Task<IActionResult> Grant(
        Guid id,
        string userId,
        [FromBody] ChatGrantRequest body,
        CancellationToken ct
    ) =>
        Guard(async () =>
            Ok(
                await service.GrantAsync(
                    id,
                    userId,
                    body.SubjectId,
                    body.Support,
                    body.ProjectRead,
                    body.WorkCreate,
                    ct
                )
            )
        );

    [HttpDelete("bindings/{id:guid}/grants/{userId}")]
    public Task<IActionResult> Revoke(Guid id, string userId, CancellationToken ct) =>
        Guard(async () =>
        {
            await service.RevokeAsync(id, userId, ct);
            return NoContent();
        });

    /// <summary>Forget one shared thread context without erasing required audit/receipt records.</summary>
    [HttpPost("bindings/{id:guid}/conversations/{rootId}/reset")]
    public Task<IActionResult> Reset(Guid id, string rootId, CancellationToken ct) =>
        Guard(async () =>
        {
            await service.ResetAsync(id, rootId, ct);
            return NoContent();
        });

    [HttpGet("bindings/{id:guid}/turns")]
    public Task<IActionResult> Turns(Guid id, CancellationToken ct) =>
        Guard(async () =>
        {
            var page = pages.Read(HttpContext);
            var rows = await service.TurnsAsync(id, page.Position, ct);
            return Ok(pages.Page(rows, page, x => x.CreatedUtc, x => x.Id));
        });

    /// <summary>Bounded per-turn delivery parts, at most64 per answer plus lifecycle status notices.</summary>
    [HttpGet("bindings/{id:guid}/turns/{turnId:guid}/replies")]
    public Task<IActionResult> Replies(Guid id, Guid turnId, CancellationToken ct) =>
        Guard(async () =>
        {
            var page = pages.Read(HttpContext, native: true);
            var after = -1;
            if (
                page.NativeCursor is { } value
                && (
                    !int.TryParse(
                        value,
                        System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out after
                    )
                    || after < 0
                )
            )
                throw new CursorRequestException("Invalid reply cursor", ErrorCodes.InvalidCursor);
            var rows = await service.RepliesAsync(id, turnId, after, page.Limit, ct);
            var items = rows.Take(page.Limit).ToArray();
            var next =
                rows.Count > page.Limit
                    ? pages.Encode(
                        page with
                        {
                            NativeCursor = items[^1]
                                .Part.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        }
                    )
                    : null;
            return Ok(new PagedResult<ChatReplyInfo>(items, next));
        });

    /// <summary>Resolve Unknown/DLQ with audit. Unknown delivery cannot be retried; delivered acknowledgement requires external evidence.</summary>
    [HttpPost("bindings/{id:guid}/turns/{turnId:guid}/resolve")]
    public Task<IActionResult> Resolve(
        Guid id,
        Guid turnId,
        [FromBody] ChatResolutionRequest body,
        CancellationToken ct
    ) =>
        Guard(async () =>
        {
            await service.ResolveAsync(id, turnId, body.ReplyId, body.Action, body.Evidence, ct);
            return NoContent();
        });

    /// <summary>Set when the route is bound to one channel (the Rocket alias). Null means any channel.</summary>
    protected virtual string? ForcedChannel => null;

    /// <summary>Hook for aliases that must announce their retirement.</summary>
    protected virtual void BeforeRequest() { }

    private string ResolveChannel(string? requested)
    {
        if (ForcedChannel is { } forced)
        {
            if (requested is not null && requested != forced)
                throw new ChatAdminException(400, "chat.channel_mismatch");
            return forced;
        }
        return requested ?? Hrm.Application.Abstractions.Chat.ChatChannelKind.Rocket;
    }

    private string? ListChannel()
    {
        var requested = Request.Query["channel"].ToString();
        if (ForcedChannel is not null)
            return ForcedChannel;
        return requested.Length == 0 ? null : requested;
    }

    private async Task<IActionResult> Guard(Func<Task<IActionResult>> operation)
    {
        BeforeRequest();
        try
        {
            return await operation();
        }
        catch (ChatAdminException ex)
        {
            return Problem(
                statusCode: ex.Status,
                title: "Haff administration request failed",
                detail: ex.Message
            );
        }
    }
}

public sealed record ChatBindingRequest(
    [Required, StringLength(64)] string ConnectionId,
    [Required, StringLength(128)] string RoomId,
    [Required, StringLength(1)] string RoomKind,
    Guid? ProjectId = null,
    [StringLength(16)] string? Channel = null
);

public sealed record ChatControlRequest(bool ReceivePaused, bool SendPaused);

public sealed record ChatGrantRequest(
    [Required, StringLength(200)] string SubjectId,
    bool Support = true,
    bool ProjectRead = false,
    bool WorkCreate = false
);

public sealed record ChatResolutionRequest(
    [Required, StringLength(30)] string Action,
    Guid? ReplyId = null,
    [StringLength(200)] string? Evidence = null
);
