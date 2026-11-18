using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Hrm.Api.Auth;
using Hrm.Api.Tenancy;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Indexing;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Indexing;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// Kích hoạt và theo dõi việc lập chỉ mục mã nguồn của một project (plan 010). <c>POST</c> chỉ xếp job vào hàng đợi
/// (Outbox → RabbitMQ → Worker) và trả 202 kèm id; trạng thái xem qua <c>GET {id}</c>. Gọi lại khi đã có job đang chờ/chạy cho
/// cùng repo+nhánh thì trả về chính job đó. projectId ở route hoặc header <c>X-Project-Id</c> như work request.
/// </summary>
[ApiController]
[Route("api/index")]
[Route("api/projects/{projectId:guid}/index")]
public sealed class IndexController : ControllerBase
{
    private static readonly Regex BranchRegex = new(
        @"^(?!-)(?!.*\.\.)[A-Za-z0-9._/-]{1,200}$",
        RegexOptions.Compiled
    );

    private readonly IndexJobService _jobs;
    private readonly IIndexJobRepository _repo;
    private readonly IIndexEnvironment _environment;
    private readonly IProjectRepository _projects;
    private readonly IProjectAccess _access;
    private readonly ProjectScopeResolver _scope;

    public IndexController(
        IndexJobService jobs,
        IIndexJobRepository repo,
        IIndexEnvironment environment,
        IProjectRepository projects,
        IProjectAccess access,
        ProjectScopeResolver scope
    )
    {
        _jobs = jobs;
        _repo = repo;
        _environment = environment;
        _projects = projects;
        _access = access;
        _scope = scope;
    }

    [HttpPost]
    [Authorize(Policy = Scopes.WorkWrite)]
    public async Task<IActionResult> Create(
        [FromBody] IndexRequest request,
        [FromRoute] Guid? projectId,
        CancellationToken ct
    )
    {
        var resolved = await ResolveProjectAsync(projectId, ProjectPermission.Run, ct);
        if (resolved.Error is not null)
            return resolved.Error;
        var project = resolved.Project!;

        var repoUrl = string.IsNullOrWhiteSpace(request.RepoUrl)
            ? project.RepoUrl
            : request.RepoUrl.Trim();
        if (string.IsNullOrWhiteSpace(repoUrl))
            return Problem(
                statusCode: 400,
                title: "RepoUrl is required (the project has no default repository)."
            );
        if (repoUrl.StartsWith('-') || !Uri.TryCreate(repoUrl, UriKind.Absolute, out _))
            return Problem(statusCode: 400, title: "RepoUrl must be an absolute URL.");

        var branch = string.IsNullOrWhiteSpace(request.Branch)
            ? project.DefaultBranch
            : request.Branch.Trim();
        if (!BranchRegex.IsMatch(branch))
            return Problem(statusCode: 400, title: "Branch contains invalid characters.");

        if (_environment.UnavailableReason is { } reason)
            return Problem(
                statusCode: 503,
                title: "Code indexing is not available",
                detail: reason
            );

        var (job, created) = await _jobs.EnqueueAsync(
            new EnqueueIndexCommand(
                project.TenantId,
                project.Id,
                repoUrl,
                branch,
                request.Full ?? false
            ),
            HttpContext.TraceIdentifier,
            ct
        );

        Response.Headers[ProjectScopeResolver.HeaderName] = project.Id.ToString("D");
        Response.Headers.Location = $"/api/index/{job.Id}";
        return Accepted(ToDto(job, alreadyActive: !created));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> GetById(
        Guid id,
        [FromRoute] Guid? projectId,
        CancellationToken ct
    )
    {
        var job = await _repo.GetAsync(id, ct);
        if (job is null)
            return NotFound();
        if (projectId is { } expected && expected != job.ProjectId)
            return NotFound();

        var access = await _access.CheckAsync(job.ProjectId, ProjectPermission.Read, ct);
        if (!access.IsAllowed)
            return Denied(access);
        return Ok(ToDto(job));
    }

    /// <summary>Các job gần nhất của project.</summary>
    [HttpGet]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> List(
        [FromRoute] Guid? projectId,
        [FromQuery] int take = 20,
        CancellationToken ct = default
    )
    {
        var resolved = await ResolveProjectAsync(projectId, ProjectPermission.Read, ct);
        if (resolved.Error is not null)
            return resolved.Error;

        if (Hrm.Api.Contract.LegacyRouteHeadersMiddleware.IsV1(Request))
        {
            var pages =
                HttpContext.RequestServices.GetRequiredService<Hrm.Api.Contract.CursorPagination>();
            var page = pages.Read(HttpContext, resolved.Project!.Id.ToString());
            var result = pages.Page(
                await _repo.ListCursorAsync(resolved.Project.Id, page.Position, ct),
                page,
                j => j.CreatedUtc,
                j => j.Id
            );
            return Ok(
                new Hrm.Contracts.Api.PagedResult<IndexJobDto>(
                    result.Items.Select(j => ToDto(j)).ToArray(),
                    result.NextCursor
                )
            );
        }
        var items = await _repo.ListAsync(resolved.Project!.Id, take, ct);
        return Ok(items.Select(j => ToDto(j)).ToList());
    }

    /// <summary>Commit đã lập chỉ mục gần nhất của repo+nhánh (404 nếu chưa từng lập chỉ mục).</summary>
    [HttpGet("state")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> State(
        [FromRoute] Guid? projectId,
        [FromQuery] string? repoUrl,
        [FromQuery] string? branch,
        CancellationToken ct
    )
    {
        var resolved = await ResolveProjectAsync(projectId, ProjectPermission.Read, ct);
        if (resolved.Error is not null)
            return resolved.Error;
        var project = resolved.Project!;

        var repo = string.IsNullOrWhiteSpace(repoUrl) ? project.RepoUrl : repoUrl;
        if (string.IsNullOrWhiteSpace(repo))
            return Problem(statusCode: 400, title: "repoUrl is required.");
        var branchName = string.IsNullOrWhiteSpace(branch) ? project.DefaultBranch : branch.Trim();

        var state = await _repo.GetStateAsync(
            project.Id,
            IndexNaming.RepoKey(repo),
            branchName,
            ct
        );
        if (state is null)
            return NotFound();

        return Ok(
            new IndexStateDto(
                state.ProjectId,
                state.RepoUrl,
                state.Branch,
                IndexNaming.CollectionBase(state.RepoUrl, state.Branch),
                state.LastIndexedCommit,
                state.LastIndexedUtc
            )
        );
    }

    private async Task<(Project? Project, IActionResult? Error)> ResolveProjectAsync(
        Guid? routeProjectId,
        ProjectPermission permission,
        CancellationToken ct
    )
    {
        var scope = _scope.Resolve(HttpContext, routeProjectId, defaultWhenMissing: true);
        if (!scope.IsValid)
            return (null, Problem(statusCode: 400, title: scope.Error));

        var target = scope.ProjectId ?? (await _projects.GetDefaultAsync(ct))?.Id;
        if (target is null)
            return (null, NotFound());

        var access = await _access.CheckAsync(target.Value, permission, ct);
        return access.IsAllowed ? (access.Project, null) : (null, Denied(access));
    }

    private IActionResult Denied(ProjectAccessResult access) =>
        access.Outcome == ProjectAccessOutcome.Forbidden
            ? Problem(
                statusCode: 403,
                title: "Forbidden",
                detail: "Your role on this project does not allow this action."
            )
            : NotFound();

    private static IndexJobDto ToDto(CodeIndexJob j, bool alreadyActive = false) =>
        new(
            j.Id,
            j.ProjectId,
            j.RepoUrl,
            j.Branch,
            IndexNaming.CollectionBase(j.RepoUrl, j.Branch),
            j.Status.ToString(),
            j.FullRequested,
            j.RanFull,
            j.FromCommit,
            j.ToCommit,
            new IndexStatsDto(
                j.FilesScanned,
                j.FilesIndexed,
                j.FilesUnchanged,
                j.FilesSkipped,
                j.FilesDeleted,
                j.FilesTruncated,
                j.ChunksUpserted,
                j.ChunksUnchanged,
                j.ChunksRemoved,
                j.ChunksSkippedSecret,
                j.EmbeddingTexts,
                j.EmbeddingChars,
                j.EmbeddingTokensEstimated
            ),
            j.DurationMs,
            j.Error,
            j.CreatedUtc,
            j.StartedUtc,
            j.CompletedUtc,
            alreadyActive
        );
}

/// <param name="Full">true = lập lại toàn bộ (bỏ qua commit đã lập chỉ mục). Mặc định tăng dần nếu đã có chỉ mục.</param>
public sealed record IndexRequest(
    [StringLength(2000)] string? RepoUrl = null,
    [StringLength(200)] string? Branch = null,
    bool? Full = null
);

public sealed record IndexStatsDto(
    int FilesScanned,
    int FilesIndexed,
    int FilesUnchanged,
    int FilesSkipped,
    int FilesDeleted,
    int FilesTruncated,
    int ChunksUpserted,
    int ChunksUnchanged,
    int ChunksRemoved,
    int ChunksSkippedSecret,
    int EmbeddingTexts,
    long EmbeddingChars,
    long EmbeddingTokensEstimated
);

/// <param name="Collection">Giá trị dùng được cho <c>CollectionName</c> của <c>/api/code-search/query</c> (phần tên gốc, chưa gồm namespace tenant).</param>
/// <param name="AlreadyActive">true nếu đã có job Queued/Running cho repo+nhánh nên không tạo job mới.</param>
public sealed record IndexJobDto(
    Guid Id,
    Guid ProjectId,
    string RepoUrl,
    string Branch,
    string Collection,
    string Status,
    bool FullRequested,
    bool RanFull,
    string? FromCommit,
    string? ToCommit,
    IndexStatsDto Stats,
    long? DurationMs,
    string? Error,
    DateTime CreatedUtc,
    DateTime? StartedUtc,
    DateTime? CompletedUtc,
    bool AlreadyActive
);

public sealed record IndexStateDto(
    Guid ProjectId,
    string RepoUrl,
    string Branch,
    string Collection,
    string LastIndexedCommit,
    DateTime LastIndexedUtc
);
