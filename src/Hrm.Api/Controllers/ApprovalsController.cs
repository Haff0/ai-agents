using System.ComponentModel.DataAnnotations;
using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>Tenant-scoped read and human decisions over an immutable approval snapshot.</summary>
[ApiController]
[Route("api/work-requests/{id:guid}/approval")]
public sealed class ApprovalsController : ControllerBase
{
    private readonly IApprovalService _approvals;
    private readonly IWorkRequestQueries _queries;
    private readonly IProjectAccess _access;

    public ApprovalsController(
        IApprovalService approvals,
        IWorkRequestQueries queries,
        IProjectAccess access
    )
    {
        _approvals = approvals;
        _queries = queries;
        _access = access;
    }

    [HttpGet]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var denied = await CheckProjectAsync(id, ProjectPermission.Read, ct);
        if (denied is not null)
            return denied;
        var info = await _approvals.GetLatestAsync(id, ct);
        return info is null ? NotFound() : Ok(info);
    }

    [HttpPost("/api/work-requests/{id:guid}/approve")]
    [Authorize(Policy = Scopes.WorkApprove)]
    public Task<IActionResult> Approve(
        Guid id,
        [FromBody] ApprovalDecisionBody body,
        CancellationToken ct
    ) => DecideAsync(id, body, approve: true, ct);

    [HttpPost("/api/work-requests/{id:guid}/reject")]
    [Authorize(Policy = Scopes.WorkApprove)]
    public Task<IActionResult> Reject(
        Guid id,
        [FromBody] ApprovalDecisionBody body,
        CancellationToken ct
    ) => DecideAsync(id, body, approve: false, ct);

    private async Task<IActionResult> DecideAsync(
        Guid id,
        ApprovalDecisionBody body,
        bool approve,
        CancellationToken ct
    )
    {
        var denied = await CheckProjectAsync(id, ProjectPermission.Run, ct);
        if (denied is not null)
            return denied;

        var actor = User.Identity?.Name;
        if (string.IsNullOrWhiteSpace(actor))
            return Forbid();
        var decision = await _approvals.DecideAsync(
            id,
            body.ExpectedHash,
            approve,
            actor,
            body.Reason,
            HttpContext.TraceIdentifier,
            ct
        );
        return decision.Outcome switch
        {
            ApprovalOperationOutcome.Ok => Ok(decision.Approval),
            ApprovalOperationOutcome.NotFound => NotFound(),
            ApprovalOperationOutcome.Forbidden => Problem(
                statusCode: 403,
                title: "Approver not allowed",
                detail: decision.Error
            ),
            _ => Problem(statusCode: 409, title: "Approval conflict", detail: decision.Error),
        };
    }

    private async Task<IActionResult?> CheckProjectAsync(
        Guid id,
        ProjectPermission permission,
        CancellationToken ct
    )
    {
        var projectId = await _queries.GetProjectIdAsync(id, ct);
        if (projectId is null)
            return NotFound();
        var result = await _access.CheckAsync(projectId.Value, permission, ct);
        if (result.IsAllowed)
            return null;
        return result.Outcome == ProjectAccessOutcome.Forbidden
            ? Problem(statusCode: 403, title: "Insufficient project role")
            : NotFound();
    }
}

public sealed record ApprovalDecisionBody(
    [Required, StringLength(64, MinimumLength = 64)] string ExpectedHash,
    [StringLength(1000)] string? Reason = null
);
