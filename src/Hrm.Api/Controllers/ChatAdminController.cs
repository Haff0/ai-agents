using Hrm.Api.Contract;
using Hrm.Infrastructure.Chat;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>Channel-neutral Haff administration. Bindings carry a <c>channel</c> (rocket, slack, teams).</summary>
[ApiController]
[Route("api/integrations/chat")]
public sealed class ChatAdminController(ChatAdminService service, CursorPagination pages)
    : ChatAdminControllerBase(service, pages) { }
