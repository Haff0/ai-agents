using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// Quản lý project và thành viên. Scope API key (project:read/project:write) là cổng thô; vai trò thành viên
/// (viewer/maintainer/owner) được kiểm tra chi tiết ở <see cref="ProjectManagement"/>.
/// </summary>
[ApiController]
[Route("api/projects")]
public sealed class ProjectsController : ControllerBase
{
    private readonly ProjectManagement _projects;

    public ProjectsController(ProjectManagement projects) => _projects = projects;

    [HttpGet]
    [Authorize(Policy = Scopes.ProjectRead)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Map(await _projects.ListAsync(ct));

    [HttpPost]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public async Task<IActionResult> Create([FromBody] ProjectRequest request, CancellationToken ct)
    {
        var (input, error) = ToInput(request);
        if (error is not null)
            return Problem(statusCode: 400, title: "Invalid project settings", detail: error);

        var result = await _projects.CreateAsync(input!, ct);
        return result.Outcome == ProjectOutcome.Created
            ? CreatedAtAction(nameof(GetById), new { id = result.Value!.Id }, result.Value)
            : Map(result);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Scopes.ProjectRead)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        Map(await _projects.GetAsync(id, ct));

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] ProjectRequest request,
        CancellationToken ct
    )
    {
        var (input, error) = ToInput(request);
        if (error is not null)
            return Problem(statusCode: 400, title: "Invalid project settings", detail: error);
        return Map(await _projects.UpdateAsync(id, input!, ct));
    }

    [HttpGet("{id:guid}/members")]
    [Authorize(Policy = Scopes.ProjectRead)]
    public async Task<IActionResult> ListMembers(Guid id, CancellationToken ct) =>
        Map(await _projects.ListMembersAsync(id, ct));

    [HttpPost("{id:guid}/members")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public async Task<IActionResult> UpsertMember(
        Guid id,
        [FromBody] AddMemberRequest request,
        CancellationToken ct
    ) => Map(await _projects.UpsertMemberAsync(id, request.SubjectId, request.Role, ct));

    [HttpDelete("{id:guid}/members/{subjectId}")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public async Task<IActionResult> RemoveMember(Guid id, string subjectId, CancellationToken ct)
    {
        var result = await _projects.RemoveMemberAsync(id, subjectId, ct);
        return result.IsSuccess ? NoContent() : Map(result);
    }

    private (ProjectInput? Input, string? Error) ToInput(ProjectRequest request)
    {
        ProjectSettings? settings = null;
        if (
            request.Settings is
            { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } element
        )
        {
            // Parse nghiêm ngặt (trường lạ bị từ chối) thay vì để model binder lặng lẽ bỏ qua.
            if (!ProjectSettingsCodec.TryParse(element.GetRawText(), out var parsed, out var error))
                return (null, error);
            settings = parsed;
        }
        return (
            new ProjectInput(request.Name, request.RepoUrl, request.DefaultBranch, settings),
            null
        );
    }

    private IActionResult Map<T>(ProjectResult<T> r) =>
        r.Outcome switch
        {
            ProjectOutcome.Ok => Ok(r.Value),
            ProjectOutcome.Created => StatusCode(StatusCodes.Status201Created, r.Value),
            ProjectOutcome.NotFound => NotFound(),
            ProjectOutcome.Forbidden => Problem(
                statusCode: 403,
                title: "Forbidden",
                detail: r.Error
            ),
            ProjectOutcome.Conflict => Problem(statusCode: 409, title: "Conflict", detail: r.Error),
            _ => ValidationProblemOf(r),
        };

    private IActionResult ValidationProblemOf<T>(ProjectResult<T> r) =>
        Problem(
            statusCode: 400,
            title: "Invalid request",
            detail: string.Join(" ", r.Errors ?? new[] { r.Error ?? "Invalid request." })
        );
}

/// <param name="Settings">Cấu hình project (JSON theo schema ProjectSettings); bỏ trống ở PUT = giữ nguyên cấu hình hiện có.</param>
public sealed record ProjectRequest(
    [Required, StringLength(200)] string Name,
    [StringLength(2000)] string? RepoUrl = null,
    [StringLength(200)] string? DefaultBranch = null,
    JsonElement? Settings = null
);

public sealed record AddMemberRequest(
    [Required, StringLength(200)] string SubjectId,
    ProjectRole Role
);
