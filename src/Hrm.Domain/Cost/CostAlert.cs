using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Cost;

/// <summary>Snapshot bất biến của threshold đã quan sát, không mutate Budget.</summary>
public sealed class CostAlert : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid BudgetId { get; private set; }
    public BudgetScope Scope { get; private set; }
    public string ScopeKey { get; private set; } = "";
    public DateTime? PeriodStartUtc { get; private set; }
    public DateTime? PeriodEndUtc { get; private set; }
    public int ThresholdPercent { get; private set; }
    public string Kind { get; private set; } = "threshold";
    public string State { get; private set; } = "open";
    public string Severity { get; private set; } = "warning";
    public string Fingerprint { get; private set; } = "";
    public decimal LimitUsd { get; private set; }
    public decimal SpentUsd { get; private set; }
    public decimal ObservedReservedUsd { get; private set; }
    public decimal ActiveReservedUsd { get; private set; }
    public string ExplainJson { get; private set; } = "{}";
    public DateTime CreatedUtc { get; private set; }

    private CostAlert() { }

    public static CostAlert Create(CostAlertSnapshot snapshot, DateTime nowUtc)
    {
        ValidateIdentity(snapshot);
        ValidateScope(snapshot, nowUtc);
        ValidatePeriod(snapshot);
        ValidateAmounts(snapshot);
        return FromSnapshot(snapshot, nowUtc, ComputeFingerprint(snapshot));
    }

    private static void ValidateIdentity(CostAlertSnapshot snapshot)
    {
        if (
            snapshot.TenantId == Guid.Empty
            || snapshot.ProjectId == Guid.Empty
            || snapshot.BudgetId == Guid.Empty
        )
            throw new ArgumentException("Alert identity must not be empty.");
    }

    private static void ValidateScope(CostAlertSnapshot snapshot, DateTime nowUtc)
    {
        var isSupported =
            snapshot.Scope
            is BudgetScope.Day
                or BudgetScope.Month
                or BudgetScope.Plan
                or BudgetScope.ScheduleMonth;
        if (
            !isSupported
            || string.IsNullOrWhiteSpace(snapshot.ScopeKey)
            || snapshot.ScopeKey.Length > Budget.MaxScopeKeyLength
            || snapshot.ThresholdPercent is < 1 or > 100
            || nowUtc.Kind != DateTimeKind.Utc
        )
            throw new ArgumentException("Invalid threshold snapshot.");
    }

    private static void ValidatePeriod(CostAlertSnapshot snapshot)
    {
        var hasValidPeriod =
            snapshot.Scope == BudgetScope.Plan
                ? snapshot.PeriodStartUtc is null && snapshot.PeriodEndUtc is null
                : snapshot.PeriodStartUtc?.Kind == DateTimeKind.Utc
                    && snapshot.PeriodEndUtc?.Kind == DateTimeKind.Utc
                    && snapshot.PeriodStartUtc.Value < snapshot.PeriodEndUtc.Value;
        if (!hasValidPeriod)
            throw new ArgumentException("Invalid threshold period.");
    }

    private static void ValidateAmounts(CostAlertSnapshot snapshot)
    {
        if (snapshot.LimitUsd <= 0 || snapshot.ActiveReservedUsd > snapshot.ObservedReservedUsd)
            throw new ArgumentException("Invalid threshold amounts.");
        var amounts = new[]
        {
            snapshot.LimitUsd,
            snapshot.SpentUsd,
            snapshot.ObservedReservedUsd,
            snapshot.ActiveReservedUsd,
        };
        foreach (var amount in amounts)
            if (
                amount < 0
                || amount >= CostRollup.MaximumCostExclusive
                || decimal.Round(amount, 6) != amount
            )
                throw new ArgumentException(
                    "Threshold money must fit decimal(28,6) without rounding."
                );
    }

    private static byte[] ComputeFingerprint(CostAlertSnapshot snapshot)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true))
        {
            // Thứ tự/byte encoding là contract stable ID, không đổi khi refactor.
            writer.Write("hrm-cost-threshold-v1");
            writer.Write(snapshot.TenantId.ToString("N"));
            writer.Write(snapshot.ProjectId.ToString("N"));
            writer.Write((int)snapshot.Scope);
            writer.Write(snapshot.ScopeKey);
            writer.Write(snapshot.ThresholdPercent);
        }
        return SHA256.HashData(bytes.ToArray());
    }

    private static CostAlert FromSnapshot(
        CostAlertSnapshot snapshot,
        DateTime nowUtc,
        byte[] hash
    ) =>
        new()
        {
            Id = new Guid(hash.AsSpan(0, 16)),
            TenantId = snapshot.TenantId,
            ProjectId = snapshot.ProjectId,
            BudgetId = snapshot.BudgetId,
            Scope = snapshot.Scope,
            ScopeKey = snapshot.ScopeKey,
            PeriodStartUtc = snapshot.PeriodStartUtc,
            PeriodEndUtc = snapshot.PeriodEndUtc,
            ThresholdPercent = snapshot.ThresholdPercent,
            LimitUsd = snapshot.LimitUsd,
            SpentUsd = snapshot.SpentUsd,
            ObservedReservedUsd = snapshot.ObservedReservedUsd,
            ActiveReservedUsd = snapshot.ActiveReservedUsd,
            Fingerprint = Convert.ToHexString(hash).ToLowerInvariant(),
            Severity = snapshot.ThresholdPercent == 100 ? "critical" : "warning",
            CreatedUtc = nowUtc,
            ExplainJson = BuildExplanation(snapshot),
        };

    private static string BuildExplanation(CostAlertSnapshot snapshot) =>
        JsonSerializer.Serialize(
            new
            {
                budgetId = snapshot.BudgetId,
                scope = snapshot.Scope.ToString(),
                thresholdPercent = snapshot.ThresholdPercent,
                limitUsd = snapshot.LimitUsd,
                spentUsd = snapshot.SpentUsd,
                observedReservedUsd = snapshot.ObservedReservedUsd,
                activeReservedUsd = snapshot.ActiveReservedUsd,
                expiredReservationExcluded = snapshot.ActiveReservedUsd
                    < snapshot.ObservedReservedUsd,
                periodStartUtc = snapshot.PeriodStartUtc,
                periodEndUtc = snapshot.PeriodEndUtc,
            }
        );
}

/// <summary>Parameter object, không phải property/navigation của entity hoặc schema mới.</summary>
public sealed record CostAlertSnapshot
{
    public Guid TenantId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid BudgetId { get; init; }
    public BudgetScope Scope { get; init; }
    public string ScopeKey { get; init; } = "";
    public DateTime? PeriodStartUtc { get; init; }
    public DateTime? PeriodEndUtc { get; init; }
    public int ThresholdPercent { get; init; }
    public decimal LimitUsd { get; init; }
    public decimal SpentUsd { get; init; }
    public decimal ObservedReservedUsd { get; init; }
    public decimal ActiveReservedUsd { get; init; }
}
