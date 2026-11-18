using System.ComponentModel.DataAnnotations;
using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Cost;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>
/// Dự báo, cảnh báo và chính sách chi phí theo project (plan 058). Xem cần <c>work:read</c> và quyền Read trên project;
/// đổi chính sách hoặc xử lý cảnh báo cần scope ghi project và quyền Configure. Project ngoài tenant/quyền trả 404.
/// </summary>
[ApiController]
[Route("api/projects/{projectId:guid}/cost")]
public sealed class CostForecastController(
    ICostAlertService alerts,
    ICostBrakeService brakes,
    IProjectAccess access,
    ITenantContext tenant
) : ControllerBase
{
    [HttpGet("forecast")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> Forecast(Guid projectId, CancellationToken ct)
    {
        if (await Deny(projectId, ProjectPermission.Read, ct) is { } denied)
            return denied;
        Response.Headers.CacheControl = "no-store";
        return Ok(await alerts.ForecastAsync(projectId, ct));
    }

    /// <param name="kind"><c>threshold</c>, <c>forecast</c> hoặc <c>anomaly</c>.</param>
    /// <param name="state"><c>open</c>, <c>acknowledged</c>, <c>snoozed</c> hoặc <c>resolved</c>.</param>
    /// <param name="severity"><c>warning</c> hoặc <c>critical</c>.</param>
    /// <param name="cursor">Giá trị <c>nextCursor</c> của trang trước.</param>
    [HttpGet("alerts")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> ListAlerts(
        Guid projectId,
        [FromQuery] string? kind,
        [FromQuery] string? state,
        [FromQuery] string? severity,
        [FromQuery] string? cursor,
        [FromQuery] int? take,
        CancellationToken ct
    )
    {
        if (await Deny(projectId, ProjectPermission.Read, ct) is { } denied)
            return denied;
        return await Guard(async () =>
        {
            var page = await alerts.ListAsync(
                projectId,
                new(kind, state, severity, cursor, take),
                ct
            );
            return Ok(
                new Hrm.Contracts.Api.PagedResult<CostAlertView>(page.Items, page.NextCursor)
            );
        });
    }

    [HttpPost("alerts/{alertId:guid}/acknowledge")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public Task<IActionResult> Acknowledge(Guid projectId, Guid alertId, CancellationToken ct) =>
        Transition(projectId, alertId, new(CostAlertActions.Acknowledge, Actor()), ct);

    [HttpPost("alerts/{alertId:guid}/snooze")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public Task<IActionResult> Snooze(
        Guid projectId,
        Guid alertId,
        [FromBody] SnoozeCostAlertRequest request,
        CancellationToken ct
    ) =>
        Transition(
            projectId,
            alertId,
            new(
                CostAlertActions.Snooze,
                Actor(),
                request.Reason,
                request.UntilUtc is { } until ? until.UtcDateTime : null
            ),
            ct
        );

    [HttpPost("alerts/{alertId:guid}/resolve")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public Task<IActionResult> Resolve(
        Guid projectId,
        Guid alertId,
        [FromBody] ResolveCostAlertRequest? request,
        CancellationToken ct
    ) =>
        Transition(projectId, alertId, new(CostAlertActions.Resolve, Actor(), request?.Reason), ct);

    [HttpGet("policy")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> GetPolicy(Guid projectId, CancellationToken ct)
    {
        if (await Deny(projectId, ProjectPermission.Read, ct) is { } denied)
            return denied;
        return Ok(await alerts.GetPolicyAsync(projectId, ct));
    }

    [HttpPut("policy")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public async Task<IActionResult> SetPolicy(
        Guid projectId,
        [FromBody] CostPolicyRequest request,
        CancellationToken ct
    )
    {
        if (await Deny(projectId, ProjectPermission.Configure, ct) is { } denied)
            return denied;
        return await Guard(async () =>
            Ok(
                await alerts.SetPolicyAsync(
                    projectId,
                    new(request.Enabled, request.Thresholds ?? []),
                    Actor(),
                    ct
                )
            )
        );
    }

    private async Task<IActionResult> Transition(
        Guid projectId,
        Guid alertId,
        CostAlertTransition transition,
        CancellationToken ct
    )
    {
        if (await Deny(projectId, ProjectPermission.Configure, ct) is { } denied)
            return denied;
        return await Guard(async () =>
            await alerts.TransitionAsync(projectId, alertId, transition, ct) is { } view
                ? Ok(view)
                : NotFound()
        );
    }

    /// <summary>Phanh chi phí của project (đang tripped và lịch sử gần đây).</summary>
    [HttpGet("brakes")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> ListBrakes(Guid projectId, CancellationToken ct)
    {
        if (await Deny(projectId, ProjectPermission.Read, ct) is { } denied)
            return denied;
        Response.Headers.CacheControl = "no-store";
        return Ok(
            new Hrm.Contracts.Api.PagedResult<CostBrakeView>(
                await brakes.ListAsync(projectId, ct),
                null
            )
        );
    }

    /// <summary>Mở lại phanh: cần quyền Configure và lý do bắt buộc; phanh không có đường tự mở.</summary>
    [HttpPost("brakes/{brakeId:guid}/release")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public async Task<IActionResult> ReleaseBrake(
        Guid projectId,
        Guid brakeId,
        [FromBody] ReleaseCostBrakeRequest request,
        CancellationToken ct
    )
    {
        if (await Deny(projectId, ProjectPermission.Configure, ct) is { } denied)
            return denied;
        return await Guard(async () =>
            await brakes.ReleaseAsync(projectId, brakeId, Actor(), request.Reason, ct) is { } view
                ? Ok(view)
                : NotFound()
        );
    }

    private string Actor() =>
        string.IsNullOrWhiteSpace(tenant.SubjectId) ? "unknown" : tenant.SubjectId!;

    private async Task<IActionResult?> Deny(
        Guid projectId,
        ProjectPermission permission,
        CancellationToken ct
    )
    {
        var result = await access.CheckAsync(projectId, permission, ct);
        if (result.IsAllowed)
            return null;
        return result.Outcome == ProjectAccessOutcome.Forbidden
            ? Problem(
                statusCode: 403,
                title: "Forbidden",
                detail: "Your role on this project does not allow this action."
            )
            : NotFound();
    }

    // Mã lỗi cố định, không phản chiếu dữ liệu người dùng.
    private async Task<IActionResult> Guard(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (CostAlertTransitionException error)
        {
            return Problem(
                statusCode: error.Code == CostAlertTransitionException.AlreadyResolved ? 409 : 400,
                title: "Invalid alert transition",
                detail: error.Code
            );
        }
        catch (CostBrakeException error)
        {
            return Problem(
                statusCode: error.Code == CostBrakeException.AlreadyReleased ? 409 : 400,
                title: "Invalid brake request",
                detail: error.Code
            );
        }
        catch (CostAlertRequestException error)
        {
            return Problem(
                statusCode: error.Code == CostAlertErrors.Conflict ? 409 : 400,
                title: "Invalid cost request",
                detail: error.Code
            );
        }
    }
}

public sealed record SnoozeCostAlertRequest(
    [Required] DateTimeOffset? UntilUtc,
    [Required, StringLength(CostAlertLifecycle.MaxReasonLength)] string Reason
);

public sealed record ResolveCostAlertRequest(
    [StringLength(CostAlertLifecycle.MaxReasonLength)] string? Reason = null
);

public sealed record CostPolicyRequest(
    bool Enabled,
    [Required, MaxLength(8)] IReadOnlyList<int>? Thresholds
);

public sealed record ReleaseCostBrakeRequest(
    [Required, StringLength(CostBrake.MaxReasonLength)] string Reason
);
