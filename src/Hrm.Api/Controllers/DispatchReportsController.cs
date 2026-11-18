using Hrm.Api.Auth;
using Hrm.Api.Tenancy;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>Dispatch report (packages, dependencies, DAG levels) stored for a dispatch anchor work request.</summary>
[ApiController]
[Route("api/work-requests/{id:guid}/dispatch-report")]
[Route("api/projects/{projectId:guid}/work-requests/{id:guid}/dispatch-report")]
public sealed class DispatchReportsController(
    IDispatchReportStore reports,
    IWorkRequestQueries queries,
    IProjectAccess access,
    ProjectScopeResolver scopeResolver
) : ControllerBase
{
    /// <summary>
    /// Safe projection of the latest dispatch report of this work request: no build log, finding counts only and
    /// redacted reasons. 404 when the request is not visible or has no dispatch report.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> Get(Guid id, [FromRoute] Guid? projectId, CancellationToken ct)
    {
        var scope = scopeResolver.Resolve(HttpContext, projectId, defaultWhenMissing: false);
        if (!scope.IsValid)
            return Problem(statusCode: 400, title: scope.Error);

        var owner = await queries.GetProjectIdAsync(id, ct);
        if (owner is null || (scope.ProjectId is { } expected && expected != owner))
            return NotFound();
        var allowed = await access.CheckAsync(owner.Value, ProjectPermission.Read, ct);
        if (!allowed.IsAllowed)
            return allowed.Outcome == ProjectAccessOutcome.Forbidden
                ? Problem(statusCode: 403, title: "Insufficient project role")
                : NotFound();

        var report = await reports.GetAsync(id, ct);
        return report is null ? NotFound() : Ok(report);
    }
}
