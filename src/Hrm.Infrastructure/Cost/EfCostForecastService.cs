using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Features.Audit;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Audit;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Infrastructure.Cost;

/// <summary>
/// Dự báo từ snapshot RepeatableRead; cảnh báo và audit hệ thống commit cùng unit. Không mutate Budget,
/// không gửi thông báo (dispatch thuộc phase sau).
/// </summary>
public sealed class EfCostForecastService(
    CostForecastTenantSession session,
    CostForecastRuntime runtime,
    CostForecastSnapshotReader reader,
    ILogger<EfCostForecastService> logger
) : ICostForecastService
{
    private const string Postgres = "Npgsql.EntityFrameworkCore.PostgreSQL";
    private const string InMemory = "Microsoft.EntityFrameworkCore.InMemory";
    private AppDbContext Db => session.Db;

    public async Task<CostThresholdBudgetPage> ReadBudgetPageAsync(
        Guid tenantId,
        Guid? afterBudgetId,
        int take,
        CancellationToken ct
    )
    {
        Validate(tenantId);
        if (take is < 1 or > 1000 || take > runtime.Options.MaxBudgetsPerTenantBatch)
            throw new ArgumentOutOfRangeException(nameof(take));
        var ids =
            Db.Database.ProviderName == Postgres
                ? await ReadPostgresBudgetIdsAsync(tenantId, afterBudgetId, take + 1, ct)
                : await ReadTestBudgetIdsAsync(tenantId, afterBudgetId, take + 1, ct);
        return new(ids.Take(take).ToArray(), ids.Count > take);
    }

    private Task<List<Guid>> ReadPostgresBudgetIdsAsync(
        Guid tenantId,
        Guid? after,
        int count,
        CancellationToken ct
    ) =>
        after is { } lower
            ? Db
                .Database.SqlQuery<Guid>(
                    $"""
                    SELECT "Id" AS "Value" FROM "Budgets"
                    WHERE "TenantId" = {tenantId} AND "Id" > {lower}
                      AND "Scope" IN ('Day', 'Month')
                    ORDER BY "Id" LIMIT {count}
                    """
                )
                .ToListAsync(ct)
            : Db
                .Database.SqlQuery<Guid>(
                    $"""
                    SELECT "Id" AS "Value" FROM "Budgets"
                    WHERE "TenantId" = {tenantId} AND "Scope" IN ('Day', 'Month')
                    ORDER BY "Id" LIMIT {count}
                    """
                )
                .ToListAsync(ct);

    private async Task<List<Guid>> ReadTestBudgetIdsAsync(
        Guid tenantId,
        Guid? after,
        int count,
        CancellationToken ct
    )
    {
        // Explicit test path không chứng minh bounded SQL/translation hoặc RLS.
        var candidates = await Db
            .Budgets.AsNoTracking()
            .Where(b =>
                b.TenantId == tenantId
                && (b.Scope == BudgetScope.Day || b.Scope == BudgetScope.Month)
            )
            .Select(b => b.Id)
            .ToListAsync(ct);
        return candidates
            .Where(id => after is null || CostThresholdGuidOrder.Compare(id, after.Value) > 0)
            .OrderBy(id => id.ToString("N"), StringComparer.Ordinal)
            .Take(count)
            .ToList();
    }

    public async Task<CostForecastResult> ForecastAsync(
        CostForecastRequest request,
        CancellationToken ct
    )
    {
        Validate(request.TenantId);
        ValidateRequest(request);
        try
        {
            await using var transaction = await BeginTransactionAsync(ct);
            var snapshot = await reader.ReadAsync(request, ct);
            return snapshot is null
                ? CostForecastResult.Skipped(CostForecastReasons.BudgetNotFound)
                : CostForecaster.Forecast(snapshot.Input, runtime.Options);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            logger.LogWarning("Cost forecast read failed: {Reason}.", FailureReason(error));
            return CostForecastResult.Unavailable(
                CostForecastStatus.Failed,
                CostForecastReasons.StorageFailure
            );
        }
        finally
        {
            Db.ChangeTracker.Clear();
        }
    }

    public async Task<CostForecastEvaluationResult> EvaluateBudgetAsync(
        Guid tenantId,
        Guid budgetId,
        CancellationToken ct
    )
    {
        Validate(tenantId);
        if (budgetId == Guid.Empty)
            throw new ArgumentException("Budget id must not be empty.", nameof(budgetId));
        // Unique conflict retry đúng một lần với transaction và lần đọc mới.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var result = await EvaluateOnceAsync(tenantId, budgetId, ct);
            if (result.Reason != CostForecastReasons.ConcurrentConflict || attempt == 1)
                return result;
        }
        throw new InvalidOperationException("Unreachable forecast retry state.");
    }

    public static long AdvisoryKey(Guid tenantId, Guid budgetId) =>
        BinaryPrimitives.ReadInt64BigEndian(
            SHA256.HashData(Encoding.UTF8.GetBytes($"hrm-cost-forecast:{tenantId:N}:{budgetId:N}"))
        );

    private void Validate(Guid tenantId)
    {
        if (
            tenantId == Guid.Empty
            || session.Tenant.IsSystem
            || session.Tenant.TenantId != tenantId
        )
            throw new InvalidOperationException(
                "Cost forecast requires a matching non-system tenant scope."
            );
        var errors = runtime.Options.Validate(force: true);
        if (errors.Count != 0)
            throw new InvalidOperationException(string.Join(" ", errors));
        if (
            Db.Database.ProviderName != Postgres
            && !(runtime.AllowInMemoryForTests && Db.Database.ProviderName == InMemory)
        )
            throw new NotSupportedException(
                "Cost forecast production storage requires PostgreSQL."
            );
        if (Db.ChangeTracker.HasChanges())
            throw new InvalidOperationException(
                "Cost forecast requires an isolated context without pending changes."
            );
    }

    private static void ValidateRequest(CostForecastRequest request)
    {
        if (request.BudgetId == Guid.Empty || request.NowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Forecast request requires a budget and a UTC clock.");
    }

    private async Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct) =>
        Db.Database.ProviderName == Postgres
            ? await Db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
            : null;

    private async Task<CostForecastEvaluationResult> EvaluateOnceAsync(
        Guid tenantId,
        Guid budgetId,
        CancellationToken ct
    )
    {
        try
        {
            return await EvaluateTransactionAsync(tenantId, budgetId, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            var reason = FailureReason(error);
            logger.LogWarning(
                "Cost forecast unit {TenantId}/{BudgetId} failed: {Reason}.",
                tenantId,
                budgetId,
                reason
            );
            return new(budgetId, CostForecastEvaluationStatus.Failed, reason);
        }
        finally
        {
            Db.ChangeTracker.Clear();
        }
    }

    private static string FailureReason(Exception error) =>
        error switch
        {
            DbUpdateException { InnerException: PostgresException { SqlState: "23505" } } =>
                CostForecastReasons.ConcurrentConflict,
            PostgresException { SqlState: "40001" } => CostForecastReasons.ConcurrentConflict,
            ArgumentException => CostForecastReasons.InvalidSource,
            OverflowException => CostForecastReasons.AggregateOverflow,
            _ => CostForecastReasons.StorageFailure,
        };

    private async Task<CostForecastEvaluationResult> EvaluateTransactionAsync(
        Guid tenantId,
        Guid budgetId,
        CancellationToken ct
    )
    {
        await using var transaction = await BeginTransactionAsync(ct);
        if (transaction is not null && !await TryLockAsync(tenantId, budgetId, ct))
            return new(budgetId, CostForecastEvaluationStatus.Busy, CostForecastReasons.Busy);
        var now = runtime.Clock.GetUtcNow().UtcDateTime;
        var snapshot = await reader.ReadAsync(new(tenantId, budgetId, now), ct);
        if (snapshot is null)
            return new(
                budgetId,
                CostForecastEvaluationStatus.Skipped,
                CostForecastReasons.BudgetNotFound
            );
        if (snapshot.Policy is { Enabled: false })
            return new(
                budgetId,
                CostForecastEvaluationStatus.Skipped,
                CostForecastReasons.PolicyDisabled
            );
        var forecast = CostForecaster.Forecast(snapshot.Input, runtime.Options);
        return await DecideAsync(new(snapshot, forecast, now), transaction, ct);
    }

    private Task<bool> TryLockAsync(Guid tenantId, Guid budgetId, CancellationToken ct) =>
        Db
            .Database.SqlQueryRaw<bool>(
                "SELECT pg_try_advisory_xact_lock({0}) AS \"Value\"",
                AdvisoryKey(tenantId, budgetId)
            )
            .SingleAsync(ct);

    private async Task<CostForecastEvaluationResult> DecideAsync(
        ForecastObservation observed,
        IDbContextTransaction? transaction,
        CancellationToken ct
    )
    {
        var budgetId = observed.Snapshot.Budget.Id;
        var forecast = observed.Forecast;
        if (forecast.Status == CostForecastStatus.Skipped)
            return new(budgetId, CostForecastEvaluationStatus.Skipped, forecast.Reasons[0]);
        if (forecast.Status == CostForecastStatus.InsufficientData)
            return new(
                budgetId,
                CostForecastEvaluationStatus.InsufficientData,
                forecast.Reasons.Count == 0 ? null : forecast.Reasons[0]
            );
        if (!ExceedsThreshold(observed.Snapshot.Budget, forecast))
            return new(budgetId, CostForecastEvaluationStatus.NoChange);
        return await StageAlertAsync(observed, transaction, ct);
    }

    // Dự báo phải VƯỢT ngưỡng (bằng nhau không cảnh báo), so trên đúng scenario đã lượng tử hóa.
    private bool ExceedsThreshold(Budget budget, CostForecastResult forecast)
    {
        var scenario =
            runtime.Options.AlertEvidence == CostForecastEvidence.ExpectedScenario
                ? forecast.ExpectedUsd
                : forecast.LowUsd;
        var threshold = budget.LimitUsd!.Value * runtime.Options.AlertThresholdPercent / 100m;
        return scenario > threshold;
    }

    private async Task<CostForecastEvaluationResult> StageAlertAsync(
        ForecastObservation observed,
        IDbContextTransaction? transaction,
        CancellationToken ct
    )
    {
        var budget = observed.Snapshot.Budget;
        var percent = runtime.Options.AlertThresholdPercent;
        var exists = await Db
            .CostForecastAlerts.AsNoTracking()
            .AnyAsync(
                a =>
                    a.TenantId == budget.TenantId
                    && a.ProjectId == budget.ProjectId
                    && a.Scope == budget.Scope
                    && a.ScopeKey == budget.ScopeKey
                    && a.ThresholdPercent == percent,
                ct
            );
        if (exists)
            return new(budget.Id, CostForecastEvaluationStatus.NoChange);
        var alert = CostForecastAlert.Create(AlertSnapshot(observed), observed.NowUtc);
        Db.CostForecastAlerts.Add(alert);
        Db.AuditEntries.Add(BuildAudit(alert));
        await Db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return new(budget.Id, CostForecastEvaluationStatus.Created);
    }

    private CostForecastAlertSnapshot AlertSnapshot(ForecastObservation observed)
    {
        var budget = observed.Snapshot.Budget;
        var forecast = observed.Forecast;
        return new()
        {
            TenantId = budget.TenantId,
            ProjectId = budget.ProjectId,
            BudgetId = budget.Id,
            Scope = budget.Scope,
            ScopeKey = budget.ScopeKey,
            PeriodStartUtc = budget.PeriodStartUtc!.Value,
            PeriodEndUtc = budget.PeriodEndUtc!.Value,
            ThresholdPercent = runtime.Options.AlertThresholdPercent,
            LimitUsd = budget.LimitUsd!.Value,
            ObservedKnownUsd = forecast.ObservedKnownUsd,
            LowUsd = forecast.LowUsd!.Value,
            ExpectedUsd = forecast.ExpectedUsd!.Value,
            HighUsd = forecast.HighUsd!.Value,
            DataAsOfUtc = forecast.DataAsOfUtc!.Value,
            ExpectedExhaustionUtc = forecast.ExpectedExhaustionUtc,
            Evidence = runtime.Options.AlertEvidence,
            AlgorithmVersion = forecast.Algorithm,
        };
    }

    // Strict stage cùng DbContext/transaction; metadata chỉ gồm tham chiếu và con số tổng hợp.
    private static AuditEntry BuildAudit(CostForecastAlert alert) =>
        AuditEntry.Create(
            alert.TenantId,
            alert.CreatedUtc,
            AuditActorTypes.System,
            "cost-forecast",
            "cost.forecast.projected",
            "CostForecastAlert",
            alert.Id.ToString("D"),
            AuditOutcome.Success,
            alert.Id.ToString("D"),
            AuditMetadataSanitizer.ToJson(
                new Dictionary<string, object?>
                {
                    ["projectId"] = alert.ProjectId,
                    ["budgetId"] = alert.BudgetId,
                    ["scope"] = alert.Scope.ToString(),
                    ["thresholdPercent"] = alert.ThresholdPercent,
                }
            )
        );

    private sealed record ForecastObservation(
        CostForecastSnapshot Snapshot,
        CostForecastResult Forecast,
        DateTime NowUtc
    );
}
