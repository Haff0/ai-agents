using Hrm.Api.Auth;
using Hrm.Api.Tenancy;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

[ApiController]
[Route("api/work-requests")]
[Route("api/projects/{projectId:guid}/work-requests")]
[Authorize(Policy = Scopes.WorkWrite)]
public sealed class PlanPreviewController(
    IPlanPreviewService previews,
    ProjectScopeResolver scope,
    IProjectRepository projects
) : ControllerBase
{
    [HttpPost("preview")]
    public async Task<IActionResult> Preview(
        [FromBody] CreateWorkRequestRequest request,
        [FromRoute] Guid? projectId,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        if (
            request.PreviewId != null
            || projectId != null && request.ProjectId != null && request.ProjectId != projectId
        )
            return Problem(statusCode: 400, title: "Invalid preview identity or project mismatch.");
        var resolved = scope.Resolve(
            HttpContext,
            projectId ?? request.ProjectId,
            defaultWhenMissing: true
        );
        if (!resolved.IsValid)
            return Problem(statusCode: 400, title: resolved.Error);
        try
        {
            return Ok(
                await previews.PreviewAsync(
                    new(
                        request.Title,
                        request.Description,
                        request.RepoUrl,
                        request.Branch,
                        request.Mode,
                        ProjectId: resolved.ProjectId,
                        UseContext: request.UseContext
                    ),
                    ct
                )
            );
        }
        catch (PreviewException ex)
        {
            return Problem(statusCode: ex.StatusCode, title: ex.Message);
        }
        catch (ProjectConfigurationException)
        {
            return Problem(statusCode: 409, title: "Invalid project configuration.");
        }
    }

    [HttpGet("previews/{previewId:guid}")]
    public async Task<IActionResult> Get(
        Guid previewId,
        [FromRoute] Guid? projectId,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        var resolved = scope.Resolve(HttpContext, projectId, defaultWhenMissing: true);
        if (!resolved.IsValid)
            return Problem(statusCode: 400, title: resolved.Error);
        var target = resolved.ProjectId ?? (await projects.GetDefaultAsync(ct))?.Id;
        if (target == null)
            return NotFound();
        try
        {
            return Ok(await previews.GetAsync(target.Value, previewId, ct));
        }
        catch (PreviewException ex)
        {
            return Problem(statusCode: ex.StatusCode, title: ex.Message);
        }
    }
}
