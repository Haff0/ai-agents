namespace Hrm.Application.Abstractions.Cost;

public interface ICostThresholdEvaluator
{
    Task<CostThresholdBudgetPage> ReadBudgetPageAsync(
        Guid tenantId,
        Guid? lowerBudgetId,
        int pageSize,
        CancellationToken ct
    );
    Task<CostThresholdEvaluationResult> EvaluateBudgetAsync(
        Guid tenantId,
        Guid budgetId,
        CancellationToken ct
    );
}
