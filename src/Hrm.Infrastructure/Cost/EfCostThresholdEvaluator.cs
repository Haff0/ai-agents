using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Features.Audit;
using Hrm.Application.Features.Cost;
using Hrm.Contracts.Events;
using Hrm.Domain.Audit;
using Hrm.Domain.Cost;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Notifications;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Infrastructure.Cost;

/// <summary>Alert, sanitized audit và qualified deliveries commit cùng unit, không mutate Budget.</summary>
public sealed class EfCostThresholdEvaluator(
    CostThresholdTenantSession session,
    CostThresholdRuntime runtime,
    ILogger<EfCostThresholdEvaluator> logger
) : ICostThresholdEvaluator
{
    private const string Postgres = "Npgsql.EntityFrameworkCore.PostgreSQL";
    private const string InMemory = "Microsoft.EntityFrameworkCore.InMemory";
    private AppDbContext Db => session.Db;

    public async Task<CostThresholdBudgetPage> ReadBudgetPageAsync(
        Guid tenantId,
        Guid? lowerBudgetId,
        int pageSize,
        CancellationToken ct
    )
    {
        Validate(tenantId);
        if (pageSize is < 1 or > 1000 || pageSize > runtime.Options.MaxBudgetsPerTenantBatch)
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        var ids =
            Db.Database.ProviderName == Postgres
                ? await ReadPostgresBudgetIdsAsync(tenantId, lowerBudgetId, pageSize + 1, ct)
                : await ReadTestBudgetIdsAsync(tenantId, lowerBudgetId, pageSize + 1, ct);
        return new(ids.Take(pageSize).ToArray(), ids.Count > pageSize);
    }

    private Task<List<Guid>> ReadPostgresBudgetIdsAsync(
        Guid tenantId,
        Guid? lower,
        int count,
        CancellationToken ct
    ) =>
        lower is { } after
            ? Db
                .Database.SqlQuery<Guid>(
                    $"""
                    SELECT "Id" AS "Value" FROM "Budgets"
                    WHERE "TenantId" = {tenantId} AND "Id" > {after}
                      AND "Scope" IN ('Day', 'Month', 'Plan', 'ScheduleMonth')
                    ORDER BY "Id" LIMIT {count}
                    """
                )
                .ToListAsync(ct)
            : Db
                .Database.SqlQuery<Guid>(
                    $"""
                    SELECT "Id" AS "Value" FROM "Budgets"
                    WHERE "TenantId" = {tenantId}
                      AND "Scope" IN ('Day', 'Month', 'Plan', 'ScheduleMonth')
                    ORDER BY "Id" LIMIT {count}
                    """
                )
                .ToListAsync(ct);

    private async Task<List<Guid>> ReadTestBudgetIdsAsync(
        Guid tenantId,
        Guid? lower,
        int count,
        CancellationToken ct
    )
    {
        // Explicit test path không chứng minh bounded SQL/translation hoặc RLS.
        var candidates = await Db
            .Budgets.AsNoTracking()
            .Where(b =>
                b.TenantId == tenantId
                && (
                    b.Scope == BudgetScope.Day
                    || b.Scope == BudgetScope.Month
                    || b.Scope == BudgetScope.Plan
                    || b.Scope == BudgetScope.ScheduleMonth
                )
            )
            .Select(b => b.Id)
            .ToListAsync(ct);
        return candidates
            .Where(id => lower is null || CostThresholdGuidOrder.Compare(id, lower.Value) > 0)
            .OrderBy(id => id.ToString("N"), StringComparer.Ordinal)
            .Take(count)
            .ToList();
    }

    public async Task<CostThresholdEvaluationResult> EvaluateBudgetAsync(
        Guid tenantId,
        Guid budgetId,
        CancellationToken ct
    )
    {
        Validate(tenantId);
        if (budgetId == Guid.Empty)
            throw new ArgumentException("Budget id must not be empty.", nameof(budgetId));
        // Unique conflict retry một lần sau rollback/đọc lại, không retry vô hạn.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var result = await EvaluateOnceAsync(tenantId, budgetId, ct);
            if (result.Reason != "concurrent_conflict" || attempt == 1)
                return result;
        }
        throw new InvalidOperationException("Unreachable threshold retry state.");
    }

    public static long AdvisoryKey(Guid tenantId, Guid budgetId) =>
        BinaryPrimitives.ReadInt64BigEndian(
            SHA256.HashData(Encoding.UTF8.GetBytes($"hrm-cost-threshold:{tenantId:N}:{budgetId:N}"))
        );

    private void Validate(Guid tenantId)
    {
        if (
            tenantId == Guid.Empty
            || session.Tenant.IsSystem
            || session.Tenant.TenantId != tenantId
        )
            throw new InvalidOperationException(
                "Threshold evaluation requires a matching non-system tenant scope."
            );
        var errors = runtime.Options.Validate(force: true);
        if (errors.Count != 0)
            throw new InvalidOperationException(string.Join(" ", errors));
        if (
            Db.Database.ProviderName != Postgres
            && !(runtime.AllowInMemoryForTests && Db.Database.ProviderName == InMemory)
        )
            throw new NotSupportedException("Threshold production storage requires PostgreSQL.");
        if (Db.ChangeTracker.HasChanges())
            throw new InvalidOperationException(
                "Threshold evaluation requires an isolated context without pending changes."
            );
    }

    private async Task<CostThresholdEvaluationResult> EvaluateOnceAsync(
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
                "Cost threshold unit {TenantId}/{BudgetId} failed: {Reason}.",
                tenantId,
                budgetId,
                reason
            );
            return new(budgetId, CostThresholdEvaluationStatus.Failed, reason);
        }
        finally
        {
            Db.ChangeTracker.Clear();
        }
    }

    private static string FailureReason(Exception error) =>
        error switch
        {
            CostThresholdLimitException => "input_limit",
            DbUpdateException { InnerException: PostgresException { SqlState: "23505" } } =>
                "concurrent_conflict",
            ArgumentException => "invalid_source",
            OverflowException => "arithmetic_overflow",
            _ => "storage_failure",
        };

    private async Task<CostThresholdEvaluationResult> EvaluateTransactionAsync(
        Guid tenantId,
        Guid budgetId,
        CancellationToken ct
    )
    {
        await using var transaction = await BeginTransactionAsync(ct);
        if (transaction is not null && !await TryLockAsync(tenantId, budgetId, ct))
            return new(budgetId, CostThresholdEvaluationStatus.Busy, "busy");
        var budget = await ReadBudgetAsync(tenantId, budgetId, ct);
        if (budget is null)
            return new(budgetId, CostThresholdEvaluationStatus.Skipped, "source_not_found");
        var policy = await ReadPolicyAsync(budget, ct);
        if (policy is { Enabled: false })
            return new(budgetId, CostThresholdEvaluationStatus.Skipped, "policy_disabled");
        return await EvaluateFreshBudgetAsync(budget, policy, transaction, ct);
    }

    private async Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct) =>
        Db.Database.ProviderName == Postgres
            ? await Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;

    private Task<bool> TryLockAsync(Guid tenantId, Guid budgetId, CancellationToken ct) =>
        Db
            .Database.SqlQueryRaw<bool>(
                "SELECT pg_try_advisory_xact_lock({0}) AS \"Value\"",
                AdvisoryKey(tenantId, budgetId)
            )
            .SingleAsync(ct);

    private async Task<Budget?> ReadBudgetAsync(Guid tenantId, Guid budgetId, CancellationToken ct)
    {
        var budget = await Db
            .Budgets.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == budgetId && b.TenantId == tenantId, ct);
        if (budget is null)
            return null;
        return await Db
            .Projects.AsNoTracking()
            .AnyAsync(p => p.Id == budget.ProjectId && p.TenantId == tenantId, ct)
            ? budget
            : null;
    }

    private async Task<CostPolicy?> ReadPolicyAsync(Budget budget, CancellationToken ct)
    {
        var policies = await Db
            .CostPolicies.AsNoTracking()
            .Where(p =>
                p.TenantId == budget.TenantId
                && (p.ProjectId == budget.ProjectId || p.ProjectId == null)
            )
            .Take(3)
            .ToListAsync(ct);
        if (
            policies.Count > 2
            || policies.GroupBy(p => p.ProjectId).Any(group => group.Count() > 1)
        )
            throw new ArgumentException("Conflicting cost policies.");
        return policies.FirstOrDefault(p => p.ProjectId == budget.ProjectId)
            ?? policies.FirstOrDefault(p => p.ProjectId is null);
    }

    private async Task<CostThresholdEvaluationResult> EvaluateFreshBudgetAsync(
        Budget budget,
        CostPolicy? policy,
        IDbContextTransaction? transaction,
        CancellationToken ct
    )
    {
        var now = runtime.Clock.GetUtcNow().UtcDateTime;
        var decision = ThresholdEvaluator.Evaluate(
            BudgetThresholdSnapshot.From(budget),
            policy?.GetThresholds() ?? [80, 100],
            now
        );
        if (decision.SkipReason is not null)
            return new(budget.Id, CostThresholdEvaluationStatus.Skipped, decision.SkipReason);
        var recorded = await ReadRecordedThresholdsAsync(budget, ct);
        var pending = decision.Thresholds.Except(recorded).ToArray();
        if (pending.Length == 0)
            return new(budget.Id, CostThresholdEvaluationStatus.NoChange);
        var recipients = await ReadRecipientsAsync(budget, ct);
        Db.ChangeTracker.Clear();
        var deliveryCount = StageCrossings(new(budget, decision, now), pending, recipients);
        await Db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return new(budget.Id, CostThresholdEvaluationStatus.Created)
        {
            AlertsCreated = pending.Length,
            DeliveriesCreated = deliveryCount,
        };
    }

    private Task<List<int>> ReadRecordedThresholdsAsync(Budget budget, CancellationToken ct) =>
        Db
            .CostAlerts.AsNoTracking()
            .Where(a =>
                a.TenantId == budget.TenantId
                && a.ProjectId == budget.ProjectId
                && a.Scope == budget.Scope
                && a.ScopeKey == budget.ScopeKey
            )
            .Select(a => a.ThresholdPercent)
            .ToListAsync(ct);

    private async Task<NotificationSubscription[]> ReadRecipientsAsync(
        Budget budget,
        CancellationToken ct
    )
    {
        // Qualified input được lọc trước cap, legacy/revoked không chặn alert.
        var candidates = await Db
            .NotificationSubscriptions.AsNoTracking()
            .Where(s =>
                s.TenantId == budget.TenantId
                && (s.ProjectId == null || s.ProjectId == budget.ProjectId)
                && ("," + s.EventTypes + ",").Contains(",BudgetThresholdCrossed,")
                && Db.ProjectMembers.Any(m =>
                    m.TenantId == budget.TenantId
                    && m.ProjectId == budget.ProjectId
                    && m.SubjectId == s.CreatedBy
                    && m.Role == ProjectRole.Owner
                )
            )
            .Take(runtime.Options.MaxSubscriptionsPerAlert + 1)
            .ToListAsync(ct);
        if (candidates.Count > runtime.Options.MaxSubscriptionsPerAlert)
            throw new CostThresholdLimitException();
        return candidates.Where(CostAlertNotificationAuthorization.HasExplicitOptIn).ToArray();
    }

    private int StageCrossings(
        CrossingObservation observed,
        int[] pending,
        NotificationSubscription[] recipients
    )
    {
        var deliveryCount = 0;
        foreach (var percent in pending)
        {
            var alert = CostAlert.Create(AlertSnapshot(observed, percent), observed.NowUtc);
            Db.CostAlerts.Add(alert);
            Db.AuditEntries.Add(BuildAudit(alert));
            deliveryCount += StageDeliveries(alert, recipients);
        }
        return deliveryCount;
    }

    private static CostAlertSnapshot AlertSnapshot(CrossingObservation observed, int percent) =>
        new()
        {
            TenantId = observed.Budget.TenantId,
            ProjectId = observed.Budget.ProjectId,
            BudgetId = observed.Budget.Id,
            Scope = observed.Budget.Scope,
            ScopeKey = observed.Budget.ScopeKey,
            PeriodStartUtc = observed.Budget.PeriodStartUtc,
            PeriodEndUtc = observed.Budget.PeriodEndUtc,
            ThresholdPercent = percent,
            LimitUsd = observed.Budget.LimitUsd!.Value,
            SpentUsd = observed.Budget.SpentUsd,
            ObservedReservedUsd = observed.Budget.ReservedUsd,
            ActiveReservedUsd = observed.Decision.ActiveReservedUsd,
        };

    // Strict stage cùng DbContext/transaction; không dùng audit.Append best-effort.
    private static AuditEntry BuildAudit(CostAlert alert) =>
        AuditEntry.Create(
            alert.TenantId,
            alert.CreatedUtc,
            AuditActorTypes.System,
            "cost-threshold",
            "cost.threshold.crossed",
            "CostAlert",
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
                    ["limitUsd"] = alert.LimitUsd,
                    ["spentUsd"] = alert.SpentUsd,
                    ["activeReservedUsd"] = alert.ActiveReservedUsd,
                }
            )
        );

    private int StageDeliveries(CostAlert alert, NotificationSubscription[] recipients)
    {
        var evt = BuildEvent(alert);
        var payload = evt.ToJson();
        if (
            !evt.HasValidShape()
            || Encoding.UTF8.GetByteCount(payload) > runtime.Notifications.EffectiveMaxPayloadBytes
        )
            throw new CostThresholdLimitException();
        foreach (var subscription in recipients)
            Db.NotificationDeliveries.Add(
                NotificationDelivery.Create(
                    Guid.NewGuid(),
                    alert.TenantId,
                    subscription.Id,
                    alert.Id,
                    null,
                    evt.Type,
                    payload,
                    alert.CreatedUtc
                )
            );
        return recipients.Length;
    }

    private NotificationEvent BuildEvent(CostAlert alert) =>
        new(
            NotificationEvent.CurrentSchemaVersion,
            alert.Id,
            nameof(NotificationEventType.BudgetThresholdCrossed),
            alert.CreatedUtc,
            alert.Id.ToString("D"),
            alert.TenantId,
            alert.ProjectId,
            null,
            new NotificationCostAlertRef
            {
                Id = alert.Id,
                BudgetId = alert.BudgetId,
                Scope = alert.Scope.ToString(),
                ThresholdPercent = alert.ThresholdPercent,
                LimitUsd = alert.LimitUsd,
                SpentUsd = alert.SpentUsd,
                ActiveReservedUsd = alert.ActiveReservedUsd,
                PeriodStartUtc = alert.PeriodStartUtc,
                PeriodEndUtc = alert.PeriodEndUtc,
                Link = NotificationEvent.BuildCostReportLink(runtime.Notifications.PublicBaseUrl),
            }
        );

    private sealed record CrossingObservation(
        Budget Budget,
        ThresholdCrossingDecision Decision,
        DateTime NowUtc
    );
}
