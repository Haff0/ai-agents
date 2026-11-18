using System.ComponentModel.DataAnnotations;
using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

[ApiController]
[Route("api/work-requests/{id:guid}/review-rounds")]
public sealed class ReviewRoundsController(
    IReviewRoundService rounds,
    IWorkRequestQueries queries,
    IProjectAccess access
) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> List(Guid id, CancellationToken ct) =>
        await CheckAsync(id, ProjectPermission.Read, ct) ?? Ok(await rounds.ListAsync(id, ct));

    [HttpGet("{roundId:guid}")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> Get(Guid id, Guid roundId, CancellationToken ct)
    {
        var denied = await CheckAsync(id, ProjectPermission.Read, ct);
        if (denied is not null)
            return denied;
        var round = await rounds.GetAsync(id, roundId, ct);
        return round is null ? NotFound() : Ok(round);
    }

    [HttpPost("{roundId:guid}/approve")]
    [Authorize(Policy = Scopes.WorkApprove)]
    public Task<IActionResult> Approve(
        Guid id,
        Guid roundId,
        [FromBody] ReviewDecisionBody body,
        CancellationToken ct
    ) => DecideAsync(id, roundId, body, true, ct);

    [HttpPost("{roundId:guid}/reject")]
    [Authorize(Policy = Scopes.WorkApprove)]
    public Task<IActionResult> Reject(
        Guid id,
        Guid roundId,
        [FromBody] ReviewDecisionBody body,
        CancellationToken ct
    ) => DecideAsync(id, roundId, body, false, ct);

    [HttpPost("{roundId:guid}/cancel")]
    [Authorize(Policy = Scopes.WorkApprove)]
    public async Task<IActionResult> Cancel(Guid id, Guid roundId, CancellationToken ct)
    {
        var denied = await CheckAsync(id, ProjectPermission.Run, ct);
        if (denied is not null)
            return denied;
        if (User.Identity?.Name is not { Length: > 0 } actor)
            return Forbid();
        return Result(
            await rounds.CancelAsync(id, roundId, actor, HttpContext.TraceIdentifier, ct)
        );
    }

    private async Task<IActionResult> DecideAsync(
        Guid id,
        Guid roundId,
        ReviewDecisionBody body,
        bool approve,
        CancellationToken ct
    )
    {
        var denied = await CheckAsync(id, ProjectPermission.Run, ct);
        if (denied is not null)
            return denied;
        if (User.Identity?.Name is not { Length: > 0 } actor)
            return Forbid();
        return Result(
            await rounds.DecideAsync(
                id,
                roundId,
                body.ExpectedHash,
                actor,
                approve,
                HttpContext.TraceIdentifier,
                ct
            )
        );
    }

    private IActionResult Result(ReviewDecisionResult result) =>
        result.Outcome switch
        {
            "Ok" => Ok(result.Round),
            "NotFound" => NotFound(),
            "Forbidden" => Problem(
                statusCode: 403,
                title: "Approver must differ from request creator"
            ),
            _ => Problem(
                statusCode: 409,
                title: "Review snapshot changed, expired or already decided"
            ),
        };

    private async Task<IActionResult?> CheckAsync(
        Guid id,
        ProjectPermission permission,
        CancellationToken ct
    )
    {
        var projectId = await queries.GetProjectIdAsync(id, ct);
        if (projectId is null)
            return NotFound();
        var result = await access.CheckAsync(projectId.Value, permission, ct);
        return result.IsAllowed ? null
            : result.Outcome == ProjectAccessOutcome.Forbidden
                ? Problem(statusCode: 403, title: "Insufficient project role")
            : NotFound();
    }
}

public sealed record ReviewDecisionBody(
    [Required, StringLength(64, MinimumLength = 64)] string ExpectedHash
);
