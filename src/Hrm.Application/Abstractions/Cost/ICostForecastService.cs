namespace Hrm.Application.Abstractions.Cost;

public interface ICostForecastService
{
    Task<CostThresholdBudgetPage> ReadBudgetPageAsync(
        Guid tenantId,
        Guid? afterBudgetId,
        int take,
        CancellationToken ct
    );
    Task<CostForecastResult> ForecastAsync(CostForecastRequest request, CancellationToken ct);
    Task<CostForecastEvaluationResult> EvaluateBudgetAsync(
        Guid tenantId,
        Guid budgetId,
        CancellationToken ct
    );
}
