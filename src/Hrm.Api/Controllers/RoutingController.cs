using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.Routing;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

[ApiController]
[Route("api/routing")]
public sealed class RoutingController : ControllerBase
{
    private const int MaxRows = 20000;

    private readonly IRoutingDecisionLog _log;
    private readonly ICostReportQueries _cost;
    private readonly IProjectAccess _access;

    public RoutingController(
        IRoutingDecisionLog log,
        ICostReportQueries cost,
        IProjectAccess access
    )
    {
        _log = log;
        _cost = cost;
        _access = access;
    }

    /// <summary>Báo cáo hiệu chỉnh triage: tỷ lệ leo thang, triage sai, tỷ lệ thành công theo tier, chi phí triage.</summary>
    [HttpGet("report")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<ActionResult<RoutingReport>> Report(
        [FromQuery] int days = 30,
        CancellationToken ct = default
    )
    {
        if (days is < 1 or > 365)
            return Problem(statusCode: 400, title: "days must be between 1 and 365.");

        var now = DateTime.UtcNow;
        var since = now.AddDays(-days);
        var logs = await _log.ListAsync(since, MaxRows, ct);
        var report = RoutingReportBuilder.Build(logs, since, now);
        var ids = logs.Select(l => l.WorkRequestId).ToHashSet();
        var projects = await _access.GetAccessibleProjectIdsAsync(ProjectPermission.Read, ct);
        var cost = await _cost.ListRunsAsync(
            new CostRunFilter(since, now, projects, null, null, MaxRows),
            ct
        );
        report = RoutingReportBuilder.WithUsdCosts(
            report,
            cost.Take(MaxRows).Where(r => ids.Contains(r.WorkRequestId))
        );
        if (cost.Count > MaxRows)
            report = report with
            {
                Triage = report.Triage with
                {
                    CostMeasured = false,
                    CostWithinTarget = false,
                    CostBasis = "usd-truncated",
                },
            };
        return Ok(report);
    }
}
