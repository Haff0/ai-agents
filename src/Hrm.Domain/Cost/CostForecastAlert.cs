using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Cost;

public static class CostForecastEvidence
{
    public const string LowerScenario = "LowerScenario";
    public const string ExpectedScenario = "ExpectedScenario";

    public static bool IsValid(string? value) => value is LowerScenario or ExpectedScenario;
}

/// <summary>
/// Snapshot bất biến của một dự báo vượt trần. Bảng riêng, không dùng chung dedupe với <see cref="CostAlert"/>;
/// kịch bản là phép tính cơ học chưa hiệu chuẩn, không phải khoảng tin cậy.
/// </summary>
public sealed class CostForecastAlert : Entity<Guid>, ITenantScoped
{
    public const int MaxAlgorithmVersionLength = 64;
    public const int MaxExplainLength = 4000;

    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid BudgetId { get; private set; }
    public BudgetScope Scope { get; private set; }
    public string ScopeKey { get; private set; } = "";
    public DateTime PeriodStartUtc { get; private set; }
    public DateTime PeriodEndUtc { get; private set; }
    public int ThresholdPercent { get; private set; }
    public decimal LimitUsd { get; private set; }
    public decimal ObservedKnownUsd { get; private set; }
    public decimal LowUsd { get; private set; }
    public decimal ExpectedUsd { get; private set; }
    public decimal HighUsd { get; private set; }
    public DateTime DataAsOfUtc { get; private set; }
    public DateTime? ExpectedExhaustionUtc { get; private set; }
    public string Evidence { get; private set; } = CostForecastEvidence.LowerScenario;
    public string AlgorithmVersion { get; private set; } = "";
    public string Fingerprint { get; private set; } = "";
    public string ExplainJson { get; private set; } = "{}";
    public string State { get; private set; } = "open";
    public string Severity { get; private set; } = "warning";
    public DateTime CreatedUtc { get; private set; }

    private CostForecastAlert() { }

    public static CostForecastAlert Create(CostForecastAlertSnapshot snapshot, DateTime nowUtc)
    {
        ValidateIdentity(snapshot, nowUtc);
        ValidatePeriod(snapshot);
        ValidateAmounts(snapshot);
        return FromSnapshot(snapshot, nowUtc, ComputeFingerprint(snapshot));
    }

    private static void ValidateIdentity(CostForecastAlertSnapshot snapshot, DateTime nowUtc)
    {
        var hasIdentity =
            snapshot.TenantId != Guid.Empty
            && snapshot.ProjectId != Guid.Empty
            && snapshot.BudgetId != Guid.Empty;
        var isSupported =
            snapshot.Scope is BudgetScope.Day or BudgetScope.Month
            && !string.IsNullOrWhiteSpace(snapshot.ScopeKey)
            && snapshot.ScopeKey.Length <= Budget.MaxScopeKeyLength;
        var hasLabels =
            snapshot.ThresholdPercent is >= 1 and <= 100
            && CostForecastEvidence.IsValid(snapshot.Evidence)
            && !string.IsNullOrWhiteSpace(snapshot.AlgorithmVersion)
            && snapshot.AlgorithmVersion.Length <= MaxAlgorithmVersionLength;
        if (!hasIdentity || !isSupported || !hasLabels || nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Invalid forecast alert snapshot.");
    }

    private static void ValidatePeriod(CostForecastAlertSnapshot snapshot)
    {
        var isUtc =
            snapshot.PeriodStartUtc.Kind == DateTimeKind.Utc
            && snapshot.PeriodEndUtc.Kind == DateTimeKind.Utc
            && snapshot.DataAsOfUtc.Kind == DateTimeKind.Utc;
        var isOrdered =
            snapshot.PeriodStartUtc < snapshot.PeriodEndUtc
            && snapshot.DataAsOfUtc >= snapshot.PeriodStartUtc
            && snapshot.DataAsOfUtc <= snapshot.PeriodEndUtc;
        var exhaustionFits =
            snapshot.ExpectedExhaustionUtc is not { } at
            || (
                at.Kind == DateTimeKind.Utc
                && at >= snapshot.DataAsOfUtc
                && at <= snapshot.PeriodEndUtc
            );
        if (!isUtc || !isOrdered || !exhaustionFits)
            throw new ArgumentException("Invalid forecast alert period.");
    }

    private static void ValidateAmounts(CostForecastAlertSnapshot snapshot)
    {
        var isOrdered =
            snapshot.LimitUsd > 0
            && snapshot.LowUsd <= snapshot.ExpectedUsd
            && snapshot.ExpectedUsd <= snapshot.HighUsd;
        var amounts = new[]
        {
            snapshot.LimitUsd,
            snapshot.ObservedKnownUsd,
            snapshot.LowUsd,
            snapshot.ExpectedUsd,
            snapshot.HighUsd,
        };
        // Giá trị đã lượng tử hóa 6 chữ số ở forecaster; factory từ chối thay vì để DB làm tròn ngầm.
        if (!isOrdered || amounts.Any(amount => !IsPersistableMoney(amount)))
            throw new ArgumentException(
                "Forecast money must be ordered and fit decimal(28,6) without rounding."
            );
    }

    private static bool IsPersistableMoney(decimal amount) =>
        amount >= 0
        && amount < CostRollup.MaximumCostExclusive
        && decimal.Round(amount, CostRollup.MoneyScale) == amount;

    private static byte[] ComputeFingerprint(CostForecastAlertSnapshot snapshot)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true))
        {
            // Thứ tự/byte encoding là contract stable ID; không đưa now, cap, estimate hay evidence vào dedupe.
            writer.Write("hrm-cost-forecast-v1");
            writer.Write(snapshot.TenantId.ToString("N"));
            writer.Write(snapshot.ProjectId.ToString("N"));
            writer.Write((int)snapshot.Scope);
            writer.Write(snapshot.ScopeKey);
            writer.Write(snapshot.ThresholdPercent);
        }
        return SHA256.HashData(bytes.ToArray());
    }

    private static CostForecastAlert FromSnapshot(
        CostForecastAlertSnapshot snapshot,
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
            ObservedKnownUsd = snapshot.ObservedKnownUsd,
            LowUsd = snapshot.LowUsd,
            ExpectedUsd = snapshot.ExpectedUsd,
            HighUsd = snapshot.HighUsd,
            DataAsOfUtc = snapshot.DataAsOfUtc,
            ExpectedExhaustionUtc = snapshot.ExpectedExhaustionUtc,
            Evidence = snapshot.Evidence,
            AlgorithmVersion = snapshot.AlgorithmVersion,
            Fingerprint = Convert.ToHexString(hash).ToLowerInvariant(),
            Severity = snapshot.ThresholdPercent == 100 ? "critical" : "warning",
            CreatedUtc = nowUtc,
            ExplainJson = BuildExplanation(snapshot),
        };

    private static string BuildExplanation(CostForecastAlertSnapshot snapshot)
    {
        var json = JsonSerializer.Serialize(
            new
            {
                budgetId = snapshot.BudgetId,
                scope = snapshot.Scope.ToString(),
                thresholdPercent = snapshot.ThresholdPercent,
                evidence = snapshot.Evidence,
                algorithm = snapshot.AlgorithmVersion,
                limitUsd = snapshot.LimitUsd,
                observedKnownUsd = snapshot.ObservedKnownUsd,
                lowUsd = snapshot.LowUsd,
                expectedUsd = snapshot.ExpectedUsd,
                highUsd = snapshot.HighUsd,
                dataAsOfUtc = snapshot.DataAsOfUtc,
                expectedExhaustionUtc = snapshot.ExpectedExhaustionUtc,
                scenarioNote = "mechanical scenarios, not calibrated confidence",
            }
        );
        return json.Length <= MaxExplainLength
            ? json
            : throw new ArgumentException("Forecast explanation exceeds its bound.");
    }
}

/// <summary>Parameter object, không phải property/navigation của entity.</summary>
public sealed record CostForecastAlertSnapshot
{
    public Guid TenantId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid BudgetId { get; init; }
    public BudgetScope Scope { get; init; }
    public string ScopeKey { get; init; } = "";
    public DateTime PeriodStartUtc { get; init; }
    public DateTime PeriodEndUtc { get; init; }
    public int ThresholdPercent { get; init; }
    public decimal LimitUsd { get; init; }
    public decimal ObservedKnownUsd { get; init; }
    public decimal LowUsd { get; init; }
    public decimal ExpectedUsd { get; init; }
    public decimal HighUsd { get; init; }
    public DateTime DataAsOfUtc { get; init; }
    public DateTime? ExpectedExhaustionUtc { get; init; }
    public string Evidence { get; init; } = CostForecastEvidence.LowerScenario;
    public string AlgorithmVersion { get; init; } = "";
}
