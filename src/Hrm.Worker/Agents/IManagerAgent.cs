using Hrm.Application.Features.Approvals;
using Hrm.Domain.Tasks;

namespace Hrm.Worker.Agents;

public interface IManagerAgent
{
    /// <summary>Runs the request with an AI CLI and returns the validated result summary; throws when the run fails.</summary>
    Task<string> ResumeApprovedDiffAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        CancellationToken ct = default
    ) => throw new InvalidOperationException("Manager does not support reviewed diff completion.");
    Task<string> ExecutePlanAsync(
        WorkRequest request,
        string? plan,
        CancellationToken ct = default
    );
}
