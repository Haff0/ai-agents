using Hrm.Domain.Cost;

namespace Hrm.Application.Abstractions.Cost;

public sealed record BudgetThresholdSnapshot
{
    public Guid BudgetId { get; init; }
    public Guid TenantId { get; init; }
    public Guid ProjectId { get; init; }
    public BudgetScope Scope { get; init; }
    public string ScopeKey { get; init; } = "";
    public DateTime? PeriodStartUtc { get; init; }
    public DateTime? PeriodEndUtc { get; init; }
    public decimal? LimitUsd { get; init; }
    public decimal SpentUsd { get; init; }
    public decimal ReservedUsd { get; init; }
    public DateTime? ReservedUntilUtc { get; init; }

    public static BudgetThresholdSnapshot From(Budget budget) =>
        new()
        {
            BudgetId = budget.Id,
            TenantId = budget.TenantId,
            ProjectId = budget.ProjectId,
            Scope = budget.Scope,
            ScopeKey = budget.ScopeKey,
            PeriodStartUtc = budget.PeriodStartUtc,
            PeriodEndUtc = budget.PeriodEndUtc,
            LimitUsd = budget.LimitUsd,
            SpentUsd = budget.SpentUsd,
            ReservedUsd = budget.ReservedUsd,
            ReservedUntilUtc = budget.ReservedUntilUtc,
        };
}

public sealed record ThresholdCrossingDecision(
    IReadOnlyList<int> Thresholds,
    decimal ActiveReservedUsd,
    string? SkipReason = null
);

public enum CostThresholdEvaluationStatus
{
    Created,
    NoChange,
    Skipped,
    Busy,
    Failed,
}

public sealed record CostThresholdEvaluationResult
{
    public Guid BudgetId { get; init; }
    public CostThresholdEvaluationStatus Status { get; init; }
    public int AlertsCreated { get; init; }
    public int DeliveriesCreated { get; init; }
    public string? Reason { get; init; }

    public CostThresholdEvaluationResult(
        Guid budgetId,
        CostThresholdEvaluationStatus status,
        string? reason = null
    )
    {
        BudgetId = budgetId;
        Status = status;
        Reason = reason;
    }
}

public sealed record CostThresholdBudgetPage(IReadOnlyList<Guid> BudgetIds, bool HasMore)
{
    public Guid? LastBudgetId => BudgetIds.Count == 0 ? null : BudgetIds[^1];
}

/// <summary>Canonical UUID order dùng cùng thứ tự hex với PostgreSQL uuid ORDER BY.</summary>
public static class CostThresholdGuidOrder
{
    public static int Compare(Guid left, Guid right) =>
        StringComparer.Ordinal.Compare(left.ToString("N"), right.ToString("N"));
}

/// <summary>Shared budget band giữ memory hằng số, mỗi tenant một page rồi chuyển tenant.</summary>
public sealed class CostThresholdSweepCursor
{
    public Guid? TenantAfter { get; private set; }
    public Guid? LowerBudgetId { get; private set; }
    public Guid? NextLowerBudgetId { get; private set; }
    public bool FailedBand { get; private set; }

    public void ObservePage(Guid tenantId, CostThresholdBudgetPage page)
    {
        if (tenantId == Guid.Empty || (page.HasMore && page.LastBudgetId is null))
            throw new ArgumentException("Invalid threshold cursor page.");
        if (
            page.HasMore
            && page.LastBudgetId is { } last
            && (
                NextLowerBudgetId is null
                || CostThresholdGuidOrder.Compare(last, NextLowerBudgetId.Value) < 0
            )
        )
            NextLowerBudgetId = last;
        TenantAfter = tenantId;
    }

    public void FinishSweep()
    {
        LowerBudgetId = FailedBand ? null : NextLowerBudgetId;
        TenantAfter = null;
        NextLowerBudgetId = null;
        FailedBand = false;
    }

    public void MarkPageFailure(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant must not be empty.");
        FailedBand = true;
        TenantAfter = tenantId;
    }
}

public sealed class CostThresholdLimitException : InvalidOperationException
{
    public CostThresholdLimitException()
        : base("Threshold input exceeds its bounded limit.") { }
}
