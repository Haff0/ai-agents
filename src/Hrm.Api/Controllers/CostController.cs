using Hrm.Api.Auth;
using Hrm.Api.Tenancy;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Cost;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Controllers;

/// <summary>Chi phí và ngân sách (plan 007): báo cáo tổng hợp và duyệt cho request bị chặn vì vượt ngân sách.</summary>
[ApiController]
[Route("api")]
public sealed class CostController : ControllerBase
{
    /// <summary>Số run tối đa một báo cáo đọc; vượt thì <c>truncated=true</c> (thu hẹp khoảng thời gian).</summary>
    public const int MaxRows = 50_000;

    private const int DefaultDays = 30;
    private const int MaxDays = 366;

    private readonly ICostReportQueries _reports;
    private readonly ApproveBudgetHandler _approve;
    private readonly IWorkRequestQueries _queries;
    private readonly IProjectAccess _access;
    private readonly ProjectScopeResolver _scope;
    private readonly ITenantContext _tenant;

    public CostController(
        ICostReportQueries reports,
        ApproveBudgetHandler approve,
        IWorkRequestQueries queries,
        IProjectAccess access,
        ProjectScopeResolver scope,
        ITenantContext tenant
    )
    {
        _reports = reports;
        _approve = approve;
        _queries = queries;
        _access = access;
        _scope = scope;
        _tenant = tenant;
    }

    /// <summary>
    /// Báo cáo chi phí theo model | plan | day | cli | tier | project. Chỉ gồm project mà người gọi đọc được.
    /// <c>format=markdown</c> trả bản Markdown để ghi vào <c>director/reports/&lt;plan-id&gt;.md</c>.
    /// </summary>
    [HttpGet("reports/cost")]
    [Authorize(Policy = Scopes.WorkRead)]
    public async Task<IActionResult> Cost(
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] string groupBy = CostGroupBy.Model,
        [FromQuery] Guid? workRequestId = null,
        [FromQuery] string? plan = null,
        [FromQuery] string format = "json",
        CancellationToken ct = default
    )
    {
        groupBy = groupBy.Trim().ToLowerInvariant();
        if (!CostGroupBy.IsValid(groupBy))
            return Problem(
                statusCode: 400,
                title: $"groupBy must be one of: {string.Join(", ", CostGroupBy.All)}."
            );

        var markdown = string.Equals(format, "markdown", StringComparison.OrdinalIgnoreCase);
        if (!markdown && !string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
            return Problem(statusCode: 400, title: "format must be 'json' or 'markdown'.");

        var toUtc = (to ?? DateTime.UtcNow).ToUniversalTime();
        var fromUtc = (from ?? toUtc.AddDays(-DefaultDays)).ToUniversalTime();
        if (fromUtc >= toUtc)
            return Problem(statusCode: 400, title: "'from' must be earlier than 'to'.");
        if (toUtc - fromUtc > TimeSpan.FromDays(MaxDays))
            return Problem(statusCode: 400, title: $"The range must not exceed {MaxDays} days.");

        var scope = _scope.Resolve(HttpContext, null, defaultWhenMissing: false);
        if (!scope.IsValid)
            return Problem(statusCode: 400, title: scope.Error);

        var (projectIds, error) = await ResolveReadableProjectsAsync(
            scope.ProjectId,
            workRequestId,
            ct
        );
        if (error is not null)
            return error;

        var rows = await _reports.ListRunsAsync(
            new CostRunFilter(
                fromUtc,
                toUtc,
                projectIds!,
                workRequestId,
                string.IsNullOrWhiteSpace(plan) ? null : plan.Trim(),
                MaxRows
            ),
            ct
        );

        var truncated = rows.Count > MaxRows;
        var report = CostReportBuilder.Build(
            truncated ? rows.Take(MaxRows) : rows,
            groupBy,
            fromUtc,
            toUtc,
            truncated
        );

        return markdown
            ? Content(
                CostReportMarkdown.Render(report, plan is null ? null : $"Báo cáo chi phí: {plan}"),
                "text/markdown; charset=utf-8"
            )
            : Ok(report);
    }

    /// <summary>Project người gọi được đọc: của một request, của project đang chọn, hoặc mọi project truy cập được; hoặc lỗi 404/403.</summary>
    private async Task<(
        IReadOnlyCollection<Guid>? Ids,
        IActionResult? Error
    )> ResolveReadableProjectsAsync(Guid? scopeProjectId, Guid? workRequestId, CancellationToken ct)
    {
        if (workRequestId is { } requestId)
        {
            var owner = await _queries.GetProjectIdAsync(requestId, ct);
            if (owner is null || (scopeProjectId is { } expected && expected != owner))
                return (null, NotFound());
            return await ReadableOrDeniedAsync(owner.Value, ct);
        }
        if (scopeProjectId is { } pid)
            return await ReadableOrDeniedAsync(pid, ct);
        return (await _access.GetAccessibleProjectIdsAsync(ProjectPermission.Read, ct), null);
    }

    private async Task<(
        IReadOnlyCollection<Guid>? Ids,
        IActionResult? Error
    )> ReadableOrDeniedAsync(Guid projectId, CancellationToken ct)
    {
        var access = await _access.CheckAsync(projectId, ProjectPermission.Read, ct);
        return access.IsAllowed ? (new[] { projectId }, null) : (null, Denied(access));
    }

    /// <summary>
    /// Duyệt cho request đã bị chặn <c>BudgetExceeded</c> chạy tiếp (bỏ qua trần, vẫn ghi sổ) và đưa lại vào hàng đợi.
    /// Cần scope <c>project:write</c> và vai trò chủ project (chi tiền là quyết định cấp cao hơn việc chạy).
    /// </summary>
    [HttpPost("work-requests/{id:guid}/budget-approval")]
    [Authorize(Policy = Scopes.ProjectWrite)]
    public async Task<IActionResult> ApproveBudget(
        Guid id,
        [FromBody] BudgetApprovalRequest? body,
        CancellationToken ct
    )
    {
        var scope = _scope.Resolve(HttpContext, null, defaultWhenMissing: false);
        if (!scope.IsValid)
            return Problem(statusCode: 400, title: scope.Error);

        var owner = await _queries.GetProjectIdAsync(id, ct);
        if (owner is null || (scope.ProjectId is { } expected && expected != owner))
            return NotFound();

        var access = await _access.CheckAsync(owner.Value, ProjectPermission.Configure, ct);
        if (!access.IsAllowed)
            return Denied(access);

        var approver = string.IsNullOrWhiteSpace(_tenant.SubjectId)
            ? "unknown"
            : _tenant.SubjectId!;
        var result = await _approve.HandleAsync(
            id,
            approver,
            body?.Reason,
            HttpContext.TraceIdentifier,
            ct
        );

        return result.Outcome switch
        {
            LifecycleOutcome.NotFound => NotFound(),
            LifecycleOutcome.QuotaExceeded => Problem(
                statusCode: 429,
                title: "Quota exceeded",
                detail: result.Error
            ),
            LifecycleOutcome.Conflict => Problem(
                statusCode: 409,
                title: "Cannot approve",
                detail: result.Error
            ),
            _ => Accepted(new { id = result.Id, approvedBy = approver }),
        };
    }

    private IActionResult Denied(ProjectAccessResult access) =>
        access.Outcome == ProjectAccessOutcome.Forbidden
            ? Problem(
                statusCode: 403,
                title: "Forbidden",
                detail: "Your role on this project does not allow this action."
            )
            : NotFound();
}

public sealed record BudgetApprovalRequest(
    [System.ComponentModel.DataAnnotations.StringLength(500)] string? Reason = null
);
