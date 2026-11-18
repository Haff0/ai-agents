using System.ComponentModel.DataAnnotations;
using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Features.Memory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

[ApiController]
[Route("api/projects/{id:guid}/memory")]
public sealed class ProjectMemoryController(ProjectMemoryManagement memory) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Scopes.ProjectRead)]
    public Task<IActionResult> List(
        Guid id,
        CancellationToken ct,
        [FromQuery] string? status = null,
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
                        await memory.ListCursorAsync(id, status, page.Position, ct),
                        page,
                        s => s.CreatedUtc,
                        s => s.Id
                    )
                );
            }
            return Ok(await memory.ListAsync(id, status, skip, take, ct));
        });

    [HttpGet("{noteId:guid}")]
    [Authorize(Policy = Scopes.ProjectRead)]
    public Task<IActionResult> Get(Guid id, Guid noteId, CancellationToken ct) =>
        Handle(async () => Ok(await memory.GetAsync(id, noteId, ct)));

    [HttpPost]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public Task<IActionResult> Create(
        Guid id,
        [FromBody] CreateMemoryRequest request,
        CancellationToken ct
    ) =>
        Handle(async () =>
        {
            var note = await memory.CreateAsync(id, request.Text, ct);
            return CreatedAtAction(nameof(Get), new { id, noteId = note.Id }, note);
        });

    [HttpPatch("{noteId:guid}")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public Task<IActionResult> Update(
        Guid id,
        Guid noteId,
        [FromBody] UpdateMemoryRequest request,
        CancellationToken ct
    ) =>
        Handle(async () =>
            Ok(
                await memory.UpdateAsync(
                    id,
                    noteId,
                    request.Revision,
                    request.Text,
                    request.Status,
                    ct
                )
            )
        );

    [HttpPost("{noteId:guid}/approve")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public Task<IActionResult> Approve(
        Guid id,
        Guid noteId,
        [FromBody] ApproveMemoryRequest request,
        CancellationToken ct
    ) => Handle(async () => Ok(await memory.ApproveAsync(id, noteId, request.Revision, ct)));

    private async Task<IActionResult> Handle(Func<Task<IActionResult>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return await action();
        }
        catch (MemoryRequestException ex)
        {
            return Problem(statusCode: ex.StatusCode, title: ex.Message);
        }
        catch (MemoryConflictException)
        {
            return Problem(
                statusCode: 409,
                title: "Memory revision, capacity or duplicate conflict."
            );
        }
    }
}

public sealed record CreateMemoryRequest([Required, StringLength(2000)] string Text);

public sealed record UpdateMemoryRequest(
    [Range(1, long.MaxValue)] long Revision,
    [StringLength(2000)] string? Text = null,
    [StringLength(16)] string? Status = null
);

public sealed record ApproveMemoryRequest([Range(1, long.MaxValue)] long Revision);
