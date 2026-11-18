namespace Hrm.Application.Abstractions.Cost;

public interface ICostAnomalyService
{
    Task<CostThresholdBudgetPage> ReadProjectPageAsync(
        Guid tenantId,
        Guid? afterProjectId,
        int take,
        CancellationToken ct
    );

    /// <summary>Chỉ đọc và đánh giá luật, không ghi.</summary>
    Task<CostAnomalyResult> DetectAsync(
        Guid tenantId,
        Guid projectId,
        DateTime nowUtc,
        CancellationToken ct
    );

    Task<CostAnomalyEvaluationResult> EvaluateProjectAsync(
        Guid tenantId,
        Guid projectId,
        CancellationToken ct
    );
}
