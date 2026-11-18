using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// PlanRun (plan 055): tạo từ plan, xem DAG work package, sửa DAG và duyệt theo snapshot. Không chạy AI nào trước khi một
/// người khác người tạo duyệt đúng hash của DAG.
/// </summary>
[ApiController]
[Route("api/projects/{projectId:guid}/plan-runs")]
public sealed class PlanRunsController(
    IPlanRunService service,
    IPlanRunControl control,
    IProjectAccess access
) : ControllerBase
{
    [HttpPost]
    [Authorize(Policy = Scopes.WorkWrite)]
    public async Task<IActionResult> Create(
        Guid projectId,
        [FromBody] CreatePlanRunRequest request,
        CancellationToken ct
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Run, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        if (Actor() is not { } actor)
            return Forbid();
        var project = allowed.Project!;
        var result = await service.CreateAsync(
            new PlanRunProject(project.Id, project.RepoUrl, project.DefaultBranch),
            request,
            actor,
            ct
        );
        return result.Outcome == PlanRunOutcome.Ok
            ? CreatedAtAction(
                nameof(Get),
                new { projectId, id = result.Value!.Run.Id },
                result.Value
            )
            : ToProblem(result.Outcome, result.Error);
    }

    [HttpGet]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> List(
        Guid projectId,
        [FromQuery] int take = 50,
        CancellationToken ct = default
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Read, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        return Ok(await service.ListAsync(projectId, take, ct));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> Get(
        Guid projectId,
        Guid id,
        [FromQuery] int? dagVersion,
        CancellationToken ct
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Read, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        var result = await service.GetAsync(projectId, id, dagVersion, ct);
        return result.Outcome == PlanRunOutcome.Ok
            ? Ok(result.Value)
            : ToProblem(result.Outcome, result.Error);
    }

    [HttpGet("{id:guid}/dag")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> GetDag(
        Guid projectId,
        Guid id,
        [FromQuery] int? version,
        CancellationToken ct
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Read, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        var result = await service.GetAsync(projectId, id, version, ct);
        return result.Outcome == PlanRunOutcome.Ok
            ? Ok(result.Value!.Dag)
            : ToProblem(result.Outcome, result.Error);
    }

    [HttpPut("{id:guid}/dag")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public async Task<IActionResult> UpdateDag(
        Guid projectId,
        Guid id,
        [FromBody] UpdatePlanRunDagRequest request,
        CancellationToken ct
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Run, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        if (Actor() is not { } actor)
            return Forbid();
        var result = await service.UpdateDagAsync(projectId, id, request, actor, ct);
        return result.Outcome == PlanRunOutcome.Ok
            ? Ok(result.Value)
            : ToProblem(result.Outcome, result.Error);
    }

    /// <summary>Xuất package của một phiên bản DAG ra tệp đúng mẫu <c>work-package-template.md</c>.</summary>
    [HttpGet("{id:guid}/packages/export")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> ExportPackages(
        Guid projectId,
        Guid id,
        [FromQuery] int? version,
        CancellationToken ct
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Read, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        var result = await service.ExportPackagesAsync(projectId, id, version, ct);
        return result.Outcome == PlanRunOutcome.Ok
            ? Ok(result.Value)
            : ToProblem(result.Outcome, result.Error);
    }

    /// <summary>Nạp lại package từ tệp (tạo phiên bản DAG mới; cùng đường kiểm và audit như <c>PUT dag</c>).</summary>
    [HttpPost("{id:guid}/packages/import")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public async Task<IActionResult> ImportPackages(
        Guid projectId,
        Guid id,
        [FromBody] ImportPlanPackagesRequest request,
        CancellationToken ct
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Run, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        if (Actor() is not { } actor)
            return Forbid();
        var result = await service.ImportPackagesAsync(projectId, id, request, actor, ct);
        return result.Outcome == PlanRunOutcome.Ok
            ? Ok(result.Value)
            : ToProblem(result.Outcome, result.Error);
    }

    [HttpPost("{id:guid}/approve")]
    [Authorize(Policy = Scopes.WorkApprove)]
    public async Task<IActionResult> Approve(
        Guid projectId,
        Guid id,
        [FromBody] PlanRunDecisionRequest body,
        CancellationToken ct
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Run, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        if (Actor() is not { } actor)
            return Forbid();
        var result = await service.ApproveAsync(
            projectId,
            id,
            body.ExpectedHash,
            actor,
            body.Reason,
            ct
        );
        return result.Outcome == PlanRunOutcome.Ok
            ? Ok(result.Value)
            : ToProblem(result.Outcome, result.Error);
    }

    [HttpPost("{id:guid}/reject")]
    [Authorize(Policy = Scopes.WorkApprove)]
    public async Task<IActionResult> Reject(
        Guid projectId,
        Guid id,
        [FromBody] PlanRunDecisionRequest body,
        CancellationToken ct
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Run, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        if (Actor() is not { } actor)
            return Forbid();
        var result = await service.RejectAsync(
            projectId,
            id,
            body.ExpectedHash,
            actor,
            body.Reason,
            ct
        );
        return result.Outcome == PlanRunOutcome.Ok
            ? Ok(result.Value)
            : ToProblem(result.Outcome, result.Error);
    }

    /// <summary>
    /// Server-Sent Events của PlanRun: mỗi sự kiện có <c>id</c> = số thứ tự, nối lại bằng <c>Last-Event-ID</c> (hoặc
    /// <c>?after=</c>) không mất và không trùng. Dữ liệu chỉ gồm trạng thái, định danh và con số, không có mã hay log thô.
    /// Đóng luồng khi PlanRun kết thúc và đã gửi hết sự kiện.
    /// </summary>
    [HttpGet("{id:guid}/events")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task Events(Guid projectId, Guid id, [FromQuery] long? after, CancellationToken ct)
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Read, ct);
        if (!allowed.IsAllowed)
        {
            Response.StatusCode = allowed.Outcome == ProjectAccessOutcome.Forbidden ? 403 : 404;
            return;
        }

        var cursor = after ?? 0;
        if (
            after is null
            && long.TryParse(Request.Headers["Last-Event-ID"].FirstOrDefault(), out var lastId)
            && lastId > 0
        )
            cursor = lastId;

        var first = await service.ReadEventsAsync(projectId, id, cursor, 100, ct);
        if (first.Outcome != PlanRunOutcome.Ok)
        {
            Response.StatusCode = 404;
            return;
        }

        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        var page = first.Value!;
        var lastWrite = DateTime.UtcNow;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                foreach (var e in page.Events)
                {
                    var payload = System.Text.Json.JsonSerializer.Serialize(
                        new
                        {
                            sequence = e.Sequence,
                            kind = e.Kind,
                            packageId = e.PackageId,
                            data = System.Text.Json.JsonDocument.Parse(e.DataJson).RootElement,
                            createdUtc = e.CreatedUtc,
                        }
                    );
                    await Response.WriteAsync(
                        $"id: {e.Sequence}\nevent: {e.Kind}\ndata: {payload}\n\n",
                        ct
                    );
                    cursor = e.Sequence;
                    lastWrite = DateTime.UtcNow;
                }

                if (page.Events.Count > 0)
                    await Response.Body.FlushAsync(ct);
                if (page.Terminal && page.Events.Count == 0)
                    break;
                if (
                    page.Events.Count == 0
                    && DateTime.UtcNow - lastWrite >= TimeSpan.FromSeconds(15)
                )
                {
                    await Response.WriteAsync(": heartbeat\n\n", ct);
                    await Response.Body.FlushAsync(ct);
                    lastWrite = DateTime.UtcNow;
                }

                if (page.Events.Count < 100)
                    await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                var next = await service.ReadEventsAsync(projectId, id, cursor, 100, ct);
                if (next.Outcome != PlanRunOutcome.Ok)
                    break;
                page = next.Value!;
            }
        }
        catch (OperationCanceledException) { }
    }

    [HttpPost("{id:guid}/pause")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public Task<IActionResult> Pause(
        Guid projectId,
        Guid id,
        [FromBody] PlanRunReasonRequest? body,
        CancellationToken ct
    ) =>
        Control(
            projectId,
            id,
            (actor) => control.PauseAsync(projectId, id, actor, body?.Reason, ct),
            ct
        );

    [HttpPost("{id:guid}/resume")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public Task<IActionResult> Resume(Guid projectId, Guid id, CancellationToken ct) =>
        Control(projectId, id, (actor) => control.ResumeAsync(projectId, id, actor, ct), ct);

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public Task<IActionResult> Cancel(
        Guid projectId,
        Guid id,
        [FromBody] PlanRunReasonRequest? body,
        CancellationToken ct
    ) =>
        Control(
            projectId,
            id,
            (actor) => control.CancelAsync(projectId, id, actor, body?.Reason, ct),
            ct
        );

    [HttpPost("{id:guid}/packages/{packageId}/retry")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public Task<IActionResult> RetryPackage(
        Guid projectId,
        Guid id,
        string packageId,
        CancellationToken ct
    ) =>
        Control(
            projectId,
            id,
            (actor) => control.RetryPackageAsync(projectId, id, packageId, actor, ct),
            ct
        );

    [HttpPost("{id:guid}/packages/{packageId}/skip")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public Task<IActionResult> SkipPackage(
        Guid projectId,
        Guid id,
        string packageId,
        CancellationToken ct
    ) =>
        Control(
            projectId,
            id,
            (actor) => control.SkipPackageAsync(projectId, id, packageId, actor, ct),
            ct
        );

    [HttpPost("{id:guid}/replan")]
    [Authorize(Policy = Scopes.WorkWrite)]
    public Task<IActionResult> Replan(Guid projectId, Guid id, CancellationToken ct) =>
        Control(projectId, id, (actor) => control.ReplanAsync(projectId, id, actor, ct), ct);

    private async Task<IActionResult> Control(
        Guid projectId,
        Guid id,
        Func<string, Task<PlanRunResult<PlanRunDetailDto>>> action,
        CancellationToken ct
    )
    {
        var allowed = await access.CheckAsync(projectId, ProjectPermission.Run, ct);
        if (!allowed.IsAllowed)
            return Denied(allowed);
        if (Actor() is not { } actor)
            return Forbid();
        var result = await action(actor);
        return result.Outcome == PlanRunOutcome.Ok
            ? Ok(result.Value)
            : ToProblem(result.Outcome, result.Error);
    }

    private string? Actor() =>
        string.IsNullOrWhiteSpace(User.Identity?.Name) ? null : User.Identity!.Name;

    private IActionResult Denied(ProjectAccessResult access) =>
        access.Outcome == ProjectAccessOutcome.Forbidden
            ? Problem(statusCode: 403, title: "Insufficient project role")
            : NotFound();

    private IActionResult ToProblem(PlanRunOutcome outcome, string? error) =>
        outcome switch
        {
            PlanRunOutcome.NotFound => NotFound(),
            PlanRunOutcome.Conflict => Problem(
                statusCode: 409,
                title: "Plan run conflict",
                detail: error
            ),
            PlanRunOutcome.Forbidden => Problem(
                statusCode: 403,
                title: "Approver not allowed",
                detail: error
            ),
            _ => Problem(statusCode: 422, title: "Invalid plan run request", detail: error),
        };
}
