using System.Globalization;
using Hrm.Api.Contract;
using Hrm.Application.Abstractions.Chat;
using Hrm.Infrastructure.Chat;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// Deprecated alias of the channel-neutral route <c>api/integrations/chat</c>, fixed to Rocket.Chat.
/// Behaviour is unchanged; responses announce the retirement (plan 053, Phase 4).
/// </summary>
[ApiController]
[Route("api/integrations/rocket-chat")]
public sealed class RocketChatController(ChatAdminService service, CursorPagination pages)
    : ChatAdminControllerBase(service, pages)
{
    protected override string? ForcedChannel => ChatChannelKind.Rocket;

    protected override void BeforeRequest()
    {
        Response.Headers["Deprecation"] =
            "@"
            + LegacyRouteHeadersMiddleware
                .DeprecatedSince.ToUnixTimeSeconds()
                .ToString(CultureInfo.InvariantCulture);
        Response.Headers.Append("Link", "</api/v1/integrations/chat>; rel=\"successor-version\"");
    }
}
