using System.Text.RegularExpressions;
using Hrm.Api.Auth;
using Hrm.Api.Tenancy;
using Hrm.Application.Abstractions.CodeSearch;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// Tìm kiếm mã. Collection luôn được đặt namespace theo tenant+project của người gọi (project mặc định giữ tên cũ),
/// nên một tenant không thể trỏ <c>CollectionName</c> sang dữ liệu của tenant khác.
/// </summary>
[ApiController]
[Authorize(Policy = Scopes.SearchRead)]
[Route("api/code-search")]
public sealed class CodeSearchController : ControllerBase
{
    private static readonly Regex CollectionBaseRegex = new(
        @"^[A-Za-z0-9_]{1,64}$",
        RegexOptions.Compiled
    );

    private readonly ICodeSearch _codeSearch;
    private readonly IProjectRepository _projects;
    private readonly IProjectAccess _access;
    private readonly ProjectScopeResolver _scope;

    public CodeSearchController(
        ICodeSearch codeSearch,
        IProjectRepository projects,
        IProjectAccess access,
        ProjectScopeResolver scope
    )
    {
        _codeSearch = codeSearch;
        _projects = projects;
        _access = access;
        _scope = scope;
    }

    [HttpPost("query")]
    public async Task<ActionResult<IReadOnlyList<CodeSearchResult>>> Query(
        [FromBody] CodeSearchRequest request,
        CancellationToken ct
    )
    {
        var scope = _scope.Resolve(HttpContext, null, defaultWhenMissing: true);
        if (!scope.IsValid)
            return Problem(statusCode: 400, title: scope.Error);

        var projectId = scope.ProjectId ?? (await _projects.GetDefaultAsync(ct))?.Id;
        if (projectId is null)
            return NotFound();

        var access = await _access.CheckAsync(projectId.Value, ProjectPermission.Read, ct);
        if (!access.IsAllowed)
            return access.Outcome == ProjectAccessOutcome.Forbidden
                ? Problem(statusCode: 403, title: "Forbidden")
                : NotFound();

        var baseName = string.IsNullOrWhiteSpace(request.CollectionName)
            ? CodeSearchCollections.CSharpCode
            : request.CollectionName;
        if (!CollectionBaseRegex.IsMatch(baseName))
            return Problem(statusCode: 400, title: "CollectionName contains invalid characters.");

        var project = access.Project!;
        var results = await _codeSearch.SearchAsync(
            new CodeSearchQuery
            {
                Query = request.Query,
                CollectionName = TenantNamespaces.Collection(
                    baseName,
                    project.TenantId,
                    project.Id
                ),
                RepoUrl = request.RepoUrl,
                Branch = request.Branch,
                ChunkType = request.ChunkType,
                FileType = request.FileType,
                Top = request.Top ?? 5,
                MinScore = request.MinScore ?? 0.60,
            },
            ct
        );

        return Ok(results);
    }
}

public sealed record CodeSearchRequest(
    [
        System.ComponentModel.DataAnnotations.Required,
        System.ComponentModel.DataAnnotations.StringLength(2000)
    ]
        string Query,
    string? CollectionName,
    string? RepoUrl,
    string? Branch,
    string? ChunkType,
    string? FileType,
    int? Top,
    double? MinScore
);
