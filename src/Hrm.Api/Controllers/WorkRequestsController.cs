using System.Text.Json;
using Hrm.Api.Auth;
using Hrm.Api.Tenancy;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// Work request thuộc một project. projectId có thể ở route (<c>/api/projects/{projectId}/work-requests</c>) hoặc header
/// <c>X-Project-Id</c>; thiếu cả hai khi tạo mới → project mặc định (giai đoạn chuyển tiếp).
/// Dữ liệu của tenant khác luôn là 404 (đã lọc ở tầng persistence); vai trò trong project: viewer đọc, maintainer chạy.
/// </summary>
[ApiController]
[Route("api/work-requests")]
[Route("api/projects/{projectId:guid}/work-requests")]
public sealed class WorkRequestsController : ControllerBase
{
    private static readonly System.Text.RegularExpressions.Regex BranchRegex = new(
        @"^(?!-)(?!.*\.\.)[A-Za-z0-9._/-]{1,200}$",
        System.Text.RegularExpressions.RegexOptions.Compiled
    );

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);

    private readonly IPlanPreviewService _previews;
    private readonly CreateWorkRequestHandler _create;
    private readonly GetWorkRequestHandler _get;
    private readonly ListProjectWorkRequestsHandler _list;
    private readonly CancelWorkRequestHandler _cancel;
    private readonly RetryWorkRequestHandler _retry;
    private readonly Application.Abstractions.IWorkRepository _repo;
    private readonly IWorkRequestQueries _queries;
    private readonly IProjectRepository _projects;
    private readonly IProjectAccess _access;
    private readonly ProjectScopeResolver _scope;

    public WorkRequestsController(
        CreateWorkRequestHandler create,
        GetWorkRequestHandler get,
        ListProjectWorkRequestsHandler list,
        CancelWorkRequestHandler cancel,
        RetryWorkRequestHandler retry,
        Application.Abstractions.IWorkRepository repo,
        IWorkRequestQueries queries,
        IProjectRepository projects,
        IProjectAccess access,
        ProjectScopeResolver scope,
        IPlanPreviewService previews
    )
    {
        _previews = previews;
        _create = create;
        _get = get;
        _list = list;
        _cancel = cancel;
        _retry = retry;
        _repo = repo;
        _queries = queries;
        _projects = projects;
        _access = access;
        _scope = scope;
    }

    [HttpPost]
    [Authorize(Policy = Scopes.WorkWrite)]
    public async Task<IActionResult> Create(
        [FromBody] CreateWorkRequestRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromRoute] Guid? projectId,
        CancellationToken ct
    )
    {
        if (ValidateCreate(request, idempotencyKey, projectId) is { } invalid)
            return invalid;
        var scope = _scope.Resolve(
            HttpContext,
            projectId ?? request.ProjectId,
            defaultWhenMissing: true
        );
        if (!scope.IsValid)
            return Problem(statusCode: 400, title: scope.Error);

        var target = scope.ProjectId ?? (await _projects.GetDefaultAsync(ct))?.Id;
        if (target is null)
            return NotFound();

        var access = await _access.CheckAsync(target.Value, ProjectPermission.Run, ct);
        if (!access.IsAllowed)
            return Denied(access);
        Response.Headers[ProjectScopeResolver.HeaderName] = target.Value.ToString("D");

        var correlationId = HttpContext.TraceIdentifier;
        Guid id;
        try
        {
            if (request.Repos?.Any(r => r is null) == true)
                return Problem(statusCode: 400, title: "Repository entries cannot be null.");
            var command = BuildCreateCommand(request, idempotencyKey, target);
            if (request.Repos is not null && request.DryRun)
                return Problem(statusCode: 400, title: "Multi-repo dry-run is unavailable.");
            if (request.DryRun)
            {
                Response.Headers.CacheControl = "no-store";
                return Ok(await _previews.PreviewAsync(command, ct));
            }
            id = await _create.HandleAsync(command, correlationId, ct);
        }
        catch (Exception ex) when (IsCreateFailure(ex, request))
        {
            return CreateFailure(ex);
        }

        return CreatedAtAction(
            nameof(GetById),
            new { id },
            new
            {
                id,
                correlationId,
                projectId = target,
            }
        );
    }

    /// <summary>Kiểm tra đầu vào không cần truy cập dữ liệu; trả lỗi 400 hoặc null nếu hợp lệ.</summary>
    private IActionResult? ValidateCreate(
        CreateWorkRequestRequest request,
        string? idempotencyKey,
        Guid? projectId
    )
    {
        if (idempotencyKey is { Length: > 128 })
            return Problem(
                statusCode: 400,
                title: "Idempotency-Key must be at most 128 characters."
            );

        if (!WorkRequestModes.IsValid(request.Mode))
            return Problem(
                statusCode: 400,
                title: $"Mode must be '{WorkRequestModes.Implement}' or '{WorkRequestModes.Analyze}'."
            );
        if (
            request.RepoUrl is not null
            && (
                request.RepoUrl.StartsWith('-')
                || !Uri.TryCreate(request.RepoUrl, UriKind.Absolute, out _)
            )
        )
            return Problem(statusCode: 400, title: "RepoUrl must be an absolute URL.");
        if (request.Branch is not null && !BranchRegex.IsMatch(request.Branch))
            return Problem(statusCode: 400, title: "Branch contains invalid characters.");

        if (projectId != null && request.ProjectId != null && projectId != request.ProjectId)
            return Problem(statusCode: 400, title: "Route/body project mismatch.");
        if (request.DryRun && request.PreviewId != null)
            return Problem(statusCode: 400, title: "dryRun and previewId cannot be combined.");
        return null;
    }

    private static CreateWorkRequestCommand BuildCreateCommand(
        CreateWorkRequestRequest request,
        string? idempotencyKey,
        Guid? target
    ) =>
        new(
            request.Title,
            request.Description,
            request.RepoUrl,
            request.Branch,
            string.IsNullOrWhiteSpace(request.Mode)
                ? null
                : WorkRequestModes.Normalize(request.Mode),
            idempotencyKey,
            target,
            request.UseContext,
            PreviewId: request.PreviewId,
            Repos: request
                .Repos?.Select(r => new Hrm.Domain.Repositories.RepoTarget(
                    r.Alias,
                    r.RepoUrl,
                    r.BaseBranch,
                    r.Role,
                    r.DependsOn
                ))
                .ToArray(),
            IntegrationCommands: request.IntegrationCommands,
            TriggerSource: RunTriggerSources.Api
        );

    private static bool IsCreateFailure(Exception ex, CreateWorkRequestRequest request) =>
        ex
            is Hrm.Application.Abstractions.MultiRepo.MultiRepoException
                or PreviewException
                or ProjectNotFoundException
                or QuotaExceededException
                or ProjectConfigurationException
        || ex is ArgumentException && request.Repos is not null;

    /// <summary>Đổi lỗi nghiệp vụ khi tạo work request thành phản hồi HTTP tương ứng.</summary>
    private IActionResult CreateFailure(Exception ex) =>
        ex switch
        {
            Hrm.Application.Abstractions.MultiRepo.MultiRepoException m => Problem(
                statusCode: m.StatusCode,
                title: m.Message
            ),
            PreviewException p => Problem(statusCode: p.StatusCode, title: p.Message),
            ProjectNotFoundException => NotFound(),
            QuotaExceededException q => QuotaExceeded(q.Message, q.RetryAfter),
            ProjectConfigurationException c => Problem(
                statusCode: 409,
                title: "Project configuration is invalid",
                detail: c.Message
            ),
            _ => Problem(statusCode: 400, title: "Invalid repository declaration."),
        };

    [HttpGet]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> List(
        [FromQuery] WorkRequestStatus? status,
        [FromRoute] Guid? projectId,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 20,
        CancellationToken ct = default
    )
    {
        var scope = _scope.Resolve(HttpContext, projectId, defaultWhenMissing: false);
        if (!scope.IsValid)
            return Problem(statusCode: 400, title: scope.Error);

        IReadOnlyCollection<Guid> projectIds;
        if (scope.ProjectId is { } pid)
        {
            var access = await _access.CheckAsync(pid, ProjectPermission.Read, ct);
            if (!access.IsAllowed)
                return Denied(access);
            projectIds = new[] { pid };
        }
        else
        {
            // Không chỉ định project: gộp mọi project mà người gọi đọc được (không bao giờ vượt tenant).
            projectIds = await _access.GetAccessibleProjectIdsAsync(ProjectPermission.Read, ct);
        }

        if (Hrm.Api.Contract.LegacyRouteHeadersMiddleware.IsV1(Request))
        {
            var pages =
                HttpContext.RequestServices.GetRequiredService<Hrm.Api.Contract.CursorPagination>();
            var page = pages.Read(HttpContext, string.Join(',', projectIds.Order()));
            var rows = await _queries.ListCursorAsync(projectIds, status, page.Position, ct);
            var result = pages.Page(rows, page, w => w.CreatedUtc, w => w.Id);
            return Ok(
                new Hrm.Contracts.Api.PagedResult<Hrm.Application.Features.WorkRequests.GetWorkRequest.WorkRequestDto>(
                    result
                        .Items.Select(
                            w => new Hrm.Application.Features.WorkRequests.GetWorkRequest.WorkRequestDto(
                                w.Id,
                                w.Title,
                                w.Status,
                                w.Summary,
                                w.UpdatedUtc,
                                w.ProjectId,
                                w.PullRequestUrl,
                                w.PullRequestNumber,
                                w.PullRequestState,
                                Source: w.Source,
                                ScheduleId: w.ScheduleId,
                                ScheduleRunId: w.ScheduleRunId
                            )
                        )
                        .ToArray(),
                    result.NextCursor
                )
            );
        }
        return Ok(await _list.HandleAsync(projectIds, status, skip, take, ct));
    }

    /// <summary>Status plus validated result (summary and AgentRuns with result.json) of a request.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> GetById(
        Guid id,
        [FromRoute] Guid? projectId,
        CancellationToken ct
    )
    {
        var denied = await AuthorizeExistingAsync(id, ProjectPermission.Read, projectId, ct);
        if (denied is not null)
            return denied;

        var result = await _get.HandleResultAsync(id, ct);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpGet("{id:guid}/result")]
    [Authorize(Policy = Scopes.WorkRead)]
    public Task<IActionResult> GetResult(
        Guid id,
        [FromRoute] Guid? projectId,
        CancellationToken ct
    ) => GetById(id, projectId, ct);

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public async Task<IActionResult> Cancel(
        Guid id,
        [FromRoute] Guid? projectId,
        CancellationToken ct
    )
    {
        var denied = await AuthorizeExistingAsync(id, ProjectPermission.Run, projectId, ct);
        if (denied is not null)
            return denied;
        return ToResult(
            await _cancel.HandleAsync(id, HttpContext.TraceIdentifier, ct),
            accepted: true
        );
    }

    [HttpPost("{id:guid}/retry")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public async Task<IActionResult> Retry(
        Guid id,
        [FromRoute] Guid? projectId,
        [FromQuery] RetryMode mode = RetryMode.Requeue,
        CancellationToken ct = default
    )
    {
        var denied = await AuthorizeExistingAsync(id, ProjectPermission.Run, projectId, ct);
        if (denied is not null)
            return denied;
        return ToResult(
            await _retry.HandleAsync(id, mode, HttpContext.TraceIdentifier, ct),
            accepted: true
        );
    }

    /// <summary>Server-Sent Events: emits a "status" event on each change and closes once the request is terminal.</summary>
    [HttpGet("{id:guid}/events")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task Events(Guid id, [FromRoute] Guid? projectId, CancellationToken ct)
    {
        var denied = await AuthorizeExistingAsync(id, ProjectPermission.Read, projectId, ct);
        if (denied is not null)
        {
            Response.StatusCode = denied is ObjectResult { StatusCode: { } code }
                ? code
                : StatusCodes.Status404NotFound;
            return;
        }

        var current = await _repo.GetStatusAsync(id, ct);
        if (current is null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        var stream = new EventStreamState();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var s = await _repo.GetStatusAsync(id, ct);
                if (s is null)
                    break;

                await WriteStatusOrHeartbeatAsync(stream, id, s.Value, ct);
                await EmitProviderAsync(stream, id, ct);
                await EmitRepairAsync(stream, id, ct);
                await EmitCandidatesAsync(stream, id, ct);
                await EmitReviewsAsync(stream, id, ct);

                if (
                    stream.Last
                    is WorkRequestStatus.Completed
                        or WorkRequestStatus.Failed
                        or WorkRequestStatus.Cancelled
                )
                    break;

                await Task.Delay(PollInterval, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // client disconnected
        }
    }

    /// <summary>Trạng thái của một luồng SSE: status gần nhất, thời điểm ghi cuối (cho heartbeat) và payload gần nhất của từng loại sự kiện.</summary>
    private sealed class EventStreamState
    {
        public WorkRequestStatus? Last { get; set; }
        public DateTime LastWrite { get; set; } = DateTime.UtcNow;
        public Dictionary<string, string> LastPayloads { get; } = new();
    }

    private static readonly JsonSerializerOptions CamelCase = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private async Task WriteEventAsync(
        EventStreamState stream,
        string name,
        string payload,
        CancellationToken ct
    )
    {
        await Response.WriteAsync($"event: {name}\ndata: {payload}\n\n", ct);
        await Response.Body.FlushAsync(ct);
        stream.LastWrite = DateTime.UtcNow;
    }

    private async Task WriteStatusOrHeartbeatAsync(
        EventStreamState stream,
        Guid id,
        (WorkRequestStatus Status, string? Summary, DateTime UpdatedUtc) s,
        CancellationToken ct
    )
    {
        if (s.Status != stream.Last)
        {
            stream.Last = s.Status;
            var payload = JsonSerializer.Serialize(
                new
                {
                    id,
                    status = stream.Last.ToString(),
                    summary = s.Summary,
                    updatedUtc = s.UpdatedUtc,
                }
            );
            await WriteEventAsync(stream, "status", payload, ct);
        }
        else if (DateTime.UtcNow - stream.LastWrite >= HeartbeatInterval)
        {
            await Response.WriteAsync(": heartbeat\n\n", ct);
            await Response.Body.FlushAsync(ct);
            stream.LastWrite = DateTime.UtcNow;
        }
    }

    /// <summary>Chỉ phát khi payload đổi và (có dữ liệu hoặc trước đó từng có); luôn ghi nhớ payload mới nhất.</summary>
    private async Task EmitIfChangedAsync(
        EventStreamState stream,
        EventFrame frame,
        CancellationToken ct
    )
    {
        stream.LastPayloads.TryGetValue(frame.Name, out var last);
        if (frame.Payload != last && (frame.HasItems || last is not null))
            await WriteEventAsync(stream, frame.Name, frame.Payload, ct);
        stream.LastPayloads[frame.Name] = frame.Payload;
    }

    /// <summary>Một sự kiện SSE ứng viên: tên, payload đã serialize và có dữ liệu hay không.</summary>
    private sealed record EventFrame(string Name, string Payload, bool HasItems);

    // Provider waits change AgentRuns while the WorkRequest remains Running. Emit a separate safe event.
    private async Task EmitProviderAsync(EventStreamState stream, Guid id, CancellationToken ct)
    {
        var providerState = (await _repo.GetRunsAsync(id, ct))
            .Where(r => r.FailureKind is not null)
            .OrderBy(r => r.StartedUtc)
            .ThenBy(r => r.Id)
            .Select(r => new
            {
                runId = r.Id,
                status = r.Status.ToString(),
                failureKind = r.FailureKind,
                retryAfterUtc = r.RetryAfterUtc,
                cli = r.Cli,
                model = r.Model,
            })
            .ToArray();
        var payload = JsonSerializer.Serialize(new { id, runs = providerState });
        await EmitIfChangedAsync(stream, new("provider", payload, providerState.Length > 0), ct);
    }

    private async Task EmitRepairAsync(EventStreamState stream, Guid id, CancellationToken ct)
    {
        var repairs = await _repo.GetRepairAttemptsAsync(id, ct);
        var payload = JsonSerializer.Serialize(
            new
            {
                id,
                attempts = repairs.Select(a => new
                {
                    attemptId = a.Id,
                    parentRunId = a.ParentRunId,
                    invocationRunId = a.InvocationRunId,
                    index = a.Index,
                    outcome = a.Outcome,
                    failureSignature = a.FailureSignature,
                    tokens = a.Tokens,
                    costUsd = a.CostUsd,
                    cli = a.Cli,
                    model = a.Model,
                    tier = a.Tier,
                    startedUtc = a.StartedUtc,
                    endedUtc = a.EndedUtc,
                }),
            }
        );
        await EmitIfChangedAsync(stream, new("repair", payload, repairs.Count > 0), ct);
    }

    private async Task EmitCandidatesAsync(EventStreamState stream, Guid id, CancellationToken ct)
    {
        var candidates = await _repo.GetCandidatesAsync(id, ct);
        var payload = JsonSerializer.Serialize(
            new { id, candidates = candidates.Select(GetWorkRequestHandler.CandidateInfo) },
            CamelCase
        );
        await EmitIfChangedAsync(stream, new("candidate", payload, candidates.Count > 0), ct);
    }

    private async Task EmitReviewsAsync(EventStreamState stream, Guid id, CancellationToken ct)
    {
        var reviewRounds = await _repo.GetReviewRoundsAsync(id, ct);
        var payload = JsonSerializer.Serialize(
            new { id, reviewRounds = reviewRounds.Select(GetWorkRequestHandler.ReviewInfo) },
            CamelCase
        );
        await EmitIfChangedAsync(stream, new("review", payload, reviewRounds.Count > 0), ct);
    }

    /// <summary>
    /// Kiểm tra work request tồn tại trong tenant hiện tại và người gọi đủ quyền trên project của nó.
    /// Trả về null nếu được phép. Khác tenant / không có vai trò → 404 (không lộ sự tồn tại); đủ vai trò nhưng thiếu quyền → 403.
    /// </summary>
    private async Task<IActionResult?> AuthorizeExistingAsync(
        Guid id,
        ProjectPermission permission,
        Guid? routeProjectId,
        CancellationToken ct
    )
    {
        var scope = _scope.Resolve(HttpContext, routeProjectId, defaultWhenMissing: false);
        if (!scope.IsValid)
            return Problem(statusCode: 400, title: scope.Error);

        var owningProject = await _queries.GetProjectIdAsync(id, ct);
        if (owningProject is null)
            return NotFound();
        if (scope.ProjectId is { } expected && expected != owningProject)
            return NotFound();

        var access = await _access.CheckAsync(owningProject.Value, permission, ct);
        return access.IsAllowed ? null : Denied(access);
    }

    private IActionResult Denied(ProjectAccessResult access) =>
        access.Outcome == ProjectAccessOutcome.Forbidden
            ? Problem(
                statusCode: 403,
                title: "Forbidden",
                detail: "Your role on this project does not allow this action."
            )
            : NotFound();

    /// <summary>429 kèm Retry-After và mã máy đọc được <c>QuotaExceeded</c> (client phân biệt với rate limit chung).</summary>
    private IActionResult QuotaExceeded(string detail, TimeSpan? retryAfter)
    {
        if (retryAfter is { } wait)
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds))
                .ToString();
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Quota exceeded",
            Detail = detail,
        };
        problem.Extensions["code"] = Hrm.Application.Features.Projects.QuotaExceededException.Code;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status429TooManyRequests };
    }

    private IActionResult ToResult(LifecycleResult r, bool accepted) =>
        r.Outcome switch
        {
            LifecycleOutcome.NotFound => NotFound(),
            LifecycleOutcome.QuotaExceeded => QuotaExceeded(
                r.Error ?? "Quota exceeded.",
                r.RetryAfter
            ),
            LifecycleOutcome.Conflict => Problem(
                statusCode: 409,
                title: "Invalid state transition",
                detail: r.Error
            ),
            _ => accepted ? Accepted(new { id = r.Id }) : Ok(new { id = r.Id }),
        };
}

public sealed record CreateWorkRequestRequest(
    [
        System.ComponentModel.DataAnnotations.Required,
        System.ComponentModel.DataAnnotations.StringLength(200)
    ]
        string Title,
    [
        System.ComponentModel.DataAnnotations.Required,
        System.ComponentModel.DataAnnotations.StringLength(20000)
    ]
        string Description,
    [System.ComponentModel.DataAnnotations.StringLength(2000)] string? RepoUrl = null,
    [System.ComponentModel.DataAnnotations.StringLength(200)] string? Branch = null,
    [System.ComponentModel.DataAnnotations.StringLength(20)] string? Mode = null,
    bool? UseContext = null,
    bool DryRun = false,
    Guid? PreviewId = null,
    Guid? ProjectId = null,
    IReadOnlyList<Hrm.Contracts.WorkRequests.RepoTargetBody>? Repos = null,
    IReadOnlyList<string>? IntegrationCommands = null
);
