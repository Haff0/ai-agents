using System.Security.Cryptography;
using System.Text;
using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Cost;

public static class CostAnomalyRules
{
    public const string SourceSpend = "source_spend";
    public const string RetryLoop = "retry_loop";
    public const string ExpensiveRun = "expensive_run";
    public const string UnpricedSpike = "unpriced_spike";
    public const string TriageShare = "triage_share";

    public static bool IsValid(string? value) =>
        value is SourceSpend or RetryLoop or ExpensiveRun or UnpricedSpike or TriageShare;
}

public static class CostAnomalySeverities
{
    public const string Warning = "warning";
    public const string Critical = "critical";

    public static bool IsValid(string? value) => value is Warning or Critical;
}

/// <summary>
/// Snapshot bất biến của một bất thường chi phí do luật xác định tạo ra. Không chứa prompt, mã hay tên người;
/// <see cref="SubjectKey"/> chỉ là nhãn nguồn hoặc Id kỹ thuật.
/// </summary>
public sealed class CostAnomalyAlert : Entity<Guid>, ITenantScoped
{
    public const int MaxSubjectKeyLength = 128;
    public const int MaxExplainLength = 2000;
    public const int MaxAlgorithmVersionLength = 64;

    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public string Rule { get; private set; } = "";
    public string SubjectKey { get; private set; } = "";
    public DateTime WindowStartUtc { get; private set; }
    public string Severity { get; private set; } = CostAnomalySeverities.Warning;
    public decimal ObservedValue { get; private set; }
    public decimal BaselineValue { get; private set; }
    public decimal? Ratio { get; private set; }
    public string Sensitivity { get; private set; } = "";
    public string AlgorithmVersion { get; private set; } = "";
    public string Fingerprint { get; private set; } = "";
    public string ExplainJson { get; private set; } = "{}";
    public string State { get; private set; } = "open";
    public DateTime CreatedUtc { get; private set; }

    private CostAnomalyAlert() { }

    public static CostAnomalyAlert Create(CostAnomalyAlertSnapshot snapshot, DateTime nowUtc)
    {
        ValidateIdentity(snapshot, nowUtc);
        ValidateAmounts(snapshot);
        return FromSnapshot(snapshot, nowUtc, ComputeFingerprint(snapshot));
    }

    private static void ValidateIdentity(CostAnomalyAlertSnapshot snapshot, DateTime nowUtc)
    {
        var hasIdentity = snapshot.TenantId != Guid.Empty && snapshot.ProjectId != Guid.Empty;
        var hasSubject =
            !string.IsNullOrWhiteSpace(snapshot.SubjectKey)
            && snapshot.SubjectKey.Length <= MaxSubjectKeyLength;
        var hasLabels =
            CostAnomalyRules.IsValid(snapshot.Rule)
            && CostAnomalySeverities.IsValid(snapshot.Severity)
            && !string.IsNullOrWhiteSpace(snapshot.Sensitivity)
            && !string.IsNullOrWhiteSpace(snapshot.AlgorithmVersion)
            && snapshot.AlgorithmVersion.Length <= MaxAlgorithmVersionLength;
        var hasClock =
            snapshot.WindowStartUtc.Kind == DateTimeKind.Utc
            && nowUtc.Kind == DateTimeKind.Utc
            && snapshot.WindowStartUtc <= nowUtc;
        if (!hasIdentity || !hasSubject || !hasLabels || !hasClock)
            throw new ArgumentException("Invalid anomaly alert snapshot.");
    }

    private static void ValidateAmounts(CostAnomalyAlertSnapshot snapshot)
    {
        var amounts = new[] { snapshot.ObservedValue, snapshot.BaselineValue };
        var ratioOk = snapshot.Ratio is null || IsPersistable(snapshot.Ratio.Value);
        if (amounts.Any(amount => !IsPersistable(amount)) || !ratioOk)
            throw new ArgumentException(
                "Anomaly values must be non-negative and fit decimal(28,6) without rounding."
            );
    }

    private static bool IsPersistable(decimal value) =>
        value >= 0
        && value < CostRollup.MaximumCostExclusive
        && decimal.Round(value, CostRollup.MoneyScale) == value;

    private static byte[] ComputeFingerprint(CostAnomalyAlertSnapshot snapshot)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true))
        {
            // Thứ tự/byte encoding là contract stable ID; không đưa giá trị đo, độ nhạy hay thuật toán vào dedupe.
            writer.Write("hrm-cost-anomaly-v1");
            writer.Write(snapshot.TenantId.ToString("N"));
            writer.Write(snapshot.ProjectId.ToString("N"));
            writer.Write(snapshot.Rule);
            writer.Write(snapshot.SubjectKey);
            writer.Write(snapshot.WindowStartUtc.Ticks);
        }
        return SHA256.HashData(bytes.ToArray());
    }

    private static CostAnomalyAlert FromSnapshot(
        CostAnomalyAlertSnapshot snapshot,
        DateTime nowUtc,
        byte[] hash
    ) =>
        new()
        {
            Id = new Guid(hash.AsSpan(0, 16)),
            TenantId = snapshot.TenantId,
            ProjectId = snapshot.ProjectId,
            Rule = snapshot.Rule,
            SubjectKey = snapshot.SubjectKey,
            WindowStartUtc = snapshot.WindowStartUtc,
            Severity = snapshot.Severity,
            ObservedValue = snapshot.ObservedValue,
            BaselineValue = snapshot.BaselineValue,
            Ratio = snapshot.Ratio,
            Sensitivity = snapshot.Sensitivity,
            AlgorithmVersion = snapshot.AlgorithmVersion,
            Fingerprint = Convert.ToHexString(hash).ToLowerInvariant(),
            ExplainJson = Bound(snapshot.ExplainJson),
            CreatedUtc = nowUtc,
        };

    private static string Bound(string explainJson) =>
        string.IsNullOrWhiteSpace(explainJson) || explainJson.Length > MaxExplainLength
            ? throw new ArgumentException("Anomaly explanation is missing or exceeds its bound.")
            : explainJson;
}

/// <summary>Parameter object, không phải property/navigation của entity.</summary>
public sealed record CostAnomalyAlertSnapshot
{
    public Guid TenantId { get; init; }
    public Guid ProjectId { get; init; }
    public string Rule { get; init; } = "";
    public string SubjectKey { get; init; } = "";
    public DateTime WindowStartUtc { get; init; }
    public string Severity { get; init; } = CostAnomalySeverities.Warning;
    public decimal ObservedValue { get; init; }
    public decimal BaselineValue { get; init; }
    public decimal? Ratio { get; init; }
    public string Sensitivity { get; init; } = "";
    public string AlgorithmVersion { get; init; } = "";
    public string ExplainJson { get; init; } = "{}";
}
