using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;

namespace Hrm.Application.Abstractions.Cost;

public sealed record DispatchCostContext(
    Guid WorkRequestId,
    string? PlanId,
    string PackageId,
    ModelTier Tier,
    Guid? ProjectId = null,
    string? TriggerSource = null
);

/// <summary>Accounts for each dispatch implementer/reviewer invocation, before the CLI can consume budget.</summary>
public interface IDispatchCostRunner
{
    Task<AiCliResult> RunAsync(
        AiCliRequest request,
        DispatchCostContext context,
        CancellationToken ct
    );

    /// <summary>
    /// Same accounting (budget reservation, AgentRun ledger, usage/cost) but the invocation is performed by
    /// <paramref name="execute"/> instead of the CLI runner - used for HTTP API calls adapted to <see cref="AiCliResult"/>.
    /// </summary>
    Task<AiCliResult> RunAsync(
        AiCliRequest request,
        DispatchCostContext context,
        Func<AiCliRequest, CancellationToken, Task<AiCliResult>> execute,
        CancellationToken ct
    ) => throw new InvalidOperationException("Custom execution accounting is unavailable.");
    Task<CostReport?> CompleteAsync(Guid workRequestId, bool completed, CancellationToken ct);
    Task SetProviderWaitAsync(
        Guid workRequestId,
        Hrm.Application.Abstractions.Providers.ProviderWait wait,
        CancellationToken ct
    ) => throw new InvalidOperationException("Provider wait persistence is unavailable.");
    Task RecordPolicyViolationAsync(
        Guid workRequestId,
        Guid runId,
        string metadata,
        CancellationToken ct
    ) => throw new InvalidOperationException("Policy violation persistence is unavailable.");
}
