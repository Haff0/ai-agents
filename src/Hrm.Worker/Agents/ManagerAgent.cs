using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Tasks;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker.Agents;

/// <summary>Hands the work request (plus the optional planner output) to the AI CLI pipeline.</summary>
public sealed class ManagerAgent : IManagerAgent
{
    private readonly CliWorkRequestExecutor _executor;
    private readonly ILogger<ManagerAgent> _logger;

    public ManagerAgent(CliWorkRequestExecutor executor, ILogger<ManagerAgent> logger)
    {
        _executor = executor;
        _logger = logger;
    }

    public Task<string> ResumeApprovedDiffAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        CancellationToken ct = default
    ) => _executor.ResumeApprovedDiffAsync(request, diff, ct);

    public async Task<string> ExecutePlanAsync(
        WorkRequest request,
        string? plan,
        CancellationToken ct = default
    )
    {
        _logger.LogInformation("Manager: running AI CLI pipeline for WorkRequest {Id}", request.Id);
        var summary = await _executor.ExecuteAsync(request, plan, ct);
        _logger.LogInformation("Manager: WorkRequest {Id} finished", request.Id);
        return summary;
    }
}
