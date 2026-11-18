using Hrm.Application.Abstractions.Cost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker;

/// <summary>Mỗi tenant một page Budget mỗi chu kỳ; mặc định tắt, lỗi một Budget không chặn Budget sau.</summary>
public sealed class CostForecastHostedService(
    IServiceScopeFactory scopes,
    CostForecastWorkerRuntime runtime,
    ILogger<CostForecastHostedService> logger
) : CostSweepHostedService<ICostForecastService>(scopes, Settings(runtime), logger)
{
    protected override string TenantSubject => "cost-forecast";

    private static CostSweepSettings Settings(CostForecastWorkerRuntime runtime) =>
        new(
            "forecast",
            runtime.Options.Enabled,
            runtime.Options.IntervalSeconds,
            runtime.Options.MaxTenantsPerCycle,
            runtime.Options.MaxBudgetsPerTenantBatch,
            () => runtime.Options.Validate(force: true),
            runtime.Clock,
            runtime.AllowInMemoryForTests
        );

    protected override Task<CostThresholdBudgetPage> ReadPageAsync(
        ICostForecastService service,
        Guid tenantId,
        CostSweepPageRequest page,
        CancellationToken ct
    ) => service.ReadBudgetPageAsync(tenantId, page.After, page.Size, ct);

    protected override async Task AttemptItemAsync(
        ICostForecastService service,
        Guid tenantId,
        Guid itemId,
        CancellationToken ct
    )
    {
        var result = await service.EvaluateBudgetAsync(tenantId, itemId, ct);
        if (
            result.Status
            is CostForecastEvaluationStatus.Busy
                or CostForecastEvaluationStatus.Failed
        )
            LogUnit(itemId, result.Status, result.Reason);
    }
}

public sealed record CostForecastWorkerRuntime(
    CostForecastOptions Options,
    TimeProvider Clock,
    bool AllowInMemoryForTests = false
);
