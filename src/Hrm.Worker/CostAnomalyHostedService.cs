using Hrm.Application.Abstractions.Cost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker;

/// <summary>Mỗi tenant một page project mỗi chu kỳ; mặc định tắt, lỗi một project không chặn project sau.</summary>
public sealed class CostAnomalyHostedService(
    IServiceScopeFactory scopes,
    CostAnomalyWorkerRuntime runtime,
    ILogger<CostAnomalyHostedService> logger
) : CostSweepHostedService<ICostAnomalyService>(scopes, Settings(runtime), logger)
{
    protected override string TenantSubject => "cost-anomaly";

    private static CostSweepSettings Settings(CostAnomalyWorkerRuntime runtime) =>
        new(
            "anomaly",
            runtime.Options.Enabled,
            runtime.Options.IntervalSeconds,
            runtime.Options.MaxTenantsPerCycle,
            runtime.Options.MaxProjectsPerTenantBatch,
            () => runtime.Options.Validate(force: true),
            runtime.Clock,
            runtime.AllowInMemoryForTests
        );

    protected override Task<CostThresholdBudgetPage> ReadPageAsync(
        ICostAnomalyService service,
        Guid tenantId,
        CostSweepPageRequest page,
        CancellationToken ct
    ) => service.ReadProjectPageAsync(tenantId, page.After, page.Size, ct);

    protected override async Task AttemptItemAsync(
        ICostAnomalyService service,
        Guid tenantId,
        Guid itemId,
        CancellationToken ct
    )
    {
        var result = await service.EvaluateProjectAsync(tenantId, itemId, ct);
        if (result.Status is CostAnomalyEvaluationStatus.Busy or CostAnomalyEvaluationStatus.Failed)
            LogUnit(itemId, result.Status, result.Reason);
    }
}

public sealed record CostAnomalyWorkerRuntime(
    CostAnomalyOptions Options,
    TimeProvider Clock,
    bool AllowInMemoryForTests = false
);
