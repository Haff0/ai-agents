using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Schedules;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.Schedules;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

[ApiController]
[Route("api/schedules")]
public sealed class SchedulesController(ScheduleManagement schedules) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Scopes.ProjectRead)]
    public Task<IActionResult> List(
        CancellationToken ct,
        [FromQuery] Guid? projectId = null,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50
    ) =>
        Handle(async () =>
        {
            if (Hrm.Api.Contract.LegacyRouteHeadersMiddleware.IsV1(Request))
            {
                var pages =
                    HttpContext.RequestServices.GetRequiredService<Hrm.Api.Contract.CursorPagination>();
                var page = pages.Read(HttpContext);
                return Ok(
                    pages.Page(
                        await schedules.ListCursorAsync(projectId, page.Position, ct),
                        page,
                        s => s.CreatedUtc,
                        s => s.Id
                    )
                );
            }
            return Ok(await schedules.ListAsync(projectId, skip, take, ct));
        });

    [HttpGet("templates")]
    [Authorize(Policy = Scopes.ProjectRead)]
    public IActionResult Templates()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(ScheduleTemplates.All);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Scopes.ProjectRead)]
    public Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        Handle(async () => Ok(await schedules.GetAsync(id, ProjectPermission.Read, ct)));

    [HttpPost]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public Task<IActionResult> Create(
        [FromBody] ScheduleDefinition definition,
        CancellationToken ct
    ) =>
        Handle(async () =>
        {
            var schedule = await schedules.CreateAsync(definition, ct);
            return CreatedAtAction(nameof(Get), new { id = schedule.Id }, schedule);
        });

    [HttpPatch("{id:guid}")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public Task<IActionResult> Patch(
        Guid id,
        [FromBody] SchedulePatch patch,
        CancellationToken ct
    ) => Handle(async () => Ok(await schedules.PatchAsync(id, patch, ct)));

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public Task<IActionResult> Delete(Guid id, [FromQuery] long revision, CancellationToken ct) =>
        Handle(async () =>
        {
            await schedules.DeleteAsync(id, revision, ct);
            return NoContent();
        });

    [HttpPost("{id:guid}/run-now")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public Task<IActionResult> RunNow(Guid id, CancellationToken ct) =>
        Handle(async () =>
            Ok(
                await schedules.RunNowAsync(
                    id,
                    Request.Headers["Idempotency-Key"].ToString(),
                    HttpContext.TraceIdentifier,
                    ct
                )
            )
        );

    [HttpGet("{id:guid}/runs")]
    [Authorize(Policy = Scopes.ProjectRead)]
    public Task<IActionResult> Runs(
        Guid id,
        CancellationToken ct,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50
    ) =>
        Handle(async () =>
        {
            if (Hrm.Api.Contract.LegacyRouteHeadersMiddleware.IsV1(Request))
            {
                var pages =
                    HttpContext.RequestServices.GetRequiredService<Hrm.Api.Contract.CursorPagination>();
                var page = pages.Read(HttpContext);
                return Ok(
                    pages.Page(
                        await schedules.RunsCursorAsync(id, page.Position, ct),
                        page,
                        s => s.CreatedUtc,
                        s => s.Id
                    )
                );
            }
            return Ok(await schedules.RunsAsync(id, skip, take, ct));
        });

    private async Task<IActionResult> Handle(Func<Task<IActionResult>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return await action();
        }
        catch (ScheduleException ex)
        {
            return Problem(statusCode: ex.StatusCode, title: ex.Message);
        }
        catch (ProjectConfigurationException)
        {
            return Problem(statusCode: 409, title: "Invalid project configuration.");
        }
    }
}
