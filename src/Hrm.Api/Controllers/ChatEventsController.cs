using Hrm.Application.Abstractions.Chat;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Hrm.Api.Controllers;

/// <summary>
/// Anonymous push endpoint for chat platforms. Authentication is the platform's own signature or token, checked by
/// the channel adapter; it never uses the API-key or bearer schemes. Not part of the public client contract.
/// </summary>
[ApiController]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/integrations/chat-events")]
[EnableRateLimiting("chat-events")]
public sealed class ChatEventsController(IChatInboundGateway gateway) : ControllerBase
{
    public const int MaxBodyBytes = 256 * 1024;

    [HttpPost("{channel}/{connection}")]
    public async Task<IActionResult> Receive(
        string channel,
        string connection,
        CancellationToken ct
    )
    {
        if (!ChatChannelKind.IsKnown(channel) || connection.Length is 0 or > 64)
            return NotFound();
        if (Request.ContentLength > MaxBodyBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge);
        using var body = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await Request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + read > MaxBodyBytes)
                return StatusCode(StatusCodes.Status413PayloadTooLarge);
            body.Write(buffer, 0, read);
        }
        var headers = Request.Headers.ToDictionary(
            x => x.Key,
            x => x.Value.ToString(),
            StringComparer.OrdinalIgnoreCase
        );
        var result = await gateway.AcceptAsync(
            channel,
            connection,
            new ChatInboundRequest(headers, body.ToArray(), DateTimeOffset.UtcNow),
            ct
        );
        return result.Body is null
            ? StatusCode(result.StatusCode)
            : new ContentResult
            {
                StatusCode = result.StatusCode,
                Content = result.Body,
                ContentType = "text/plain",
            };
    }
}
