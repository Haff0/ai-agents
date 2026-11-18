using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Tasks;

public enum RoutingOutcome
{
    Pending,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>
/// Quyết định chọn model (plan 002) cho đúng một AgentRun, kèm kết quả thực tế của run đó.
/// Dùng để hiệu chỉnh triage: so tier được chọn với việc có phải leo thang mới thành công hay không.
/// </summary>
public sealed class RoutingDecisionLog : Entity<Guid>, ITenantScoped
{
    public const int MaxReasonsLength = 2000;

    /// <summary>Tenant của request (plan 015): báo cáo hiệu chỉnh chỉ tổng hợp dữ liệu của chính tenant.</summary>
    public Guid TenantId { get; private set; } = DefaultIds.TenantId;

    public Guid WorkRequestId { get; private set; }
    public Guid AgentRunId { get; private set; }

    /// <summary>0 = quyết định ban đầu của router; 1 = chạy lại sau khi leo thang tier.</summary>
    public int EscalationIndex { get; private set; }

    public string Tier { get; private set; } = string.Empty;

    /// <summary>Rule | Triage | Fallback | Manual.</summary>
    public string Source { get; private set; } = string.Empty;

    public string Cli { get; private set; } = string.Empty;
    public string Model { get; private set; } = string.Empty;
    public string? Reasons { get; private set; }

    public int? TriageComplexity { get; private set; }
    public string? TriageTier { get; private set; }
    public string? TriageRisk { get; private set; }
    public double? TriageConfidence { get; private set; }

    /// <summary>Thời gian ra quyết định (luật + triage). Xấp xỉ chi phí triage khi chưa có token/USD (plan 007).</summary>
    public long RoutingDurationMs { get; private set; }

    public RoutingOutcome Outcome { get; private set; }
    public string? FailureKind { get; private set; }
    public long? RunDurationMs { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }

    /// <summary>Triage có trả kết quả hợp lệ hay không (false = lỗi/timeout/JSON sai, router đã rơi về mặc định).</summary>
    public bool TriageParsed => TriageTier is not null;

    private RoutingDecisionLog() { }

    public static RoutingDecisionLog Start(
        Guid workRequestId,
        Guid agentRunId,
        int escalationIndex,
        string tier,
        string source,
        string cli,
        string model,
        IEnumerable<string> reasons,
        long routingDurationMs,
        int? triageComplexity = null,
        string? triageTier = null,
        string? triageRisk = null,
        double? triageConfidence = null,
        Guid? id = null,
        Guid? tenantId = null
    )
    {
        var joined = string.Join("; ", reasons);
        return new RoutingDecisionLog
        {
            Id = id ?? Guid.NewGuid(),
            TenantId = tenantId ?? DefaultIds.TenantId,
            WorkRequestId = workRequestId,
            AgentRunId = agentRunId,
            EscalationIndex = escalationIndex,
            Tier = tier,
            Source = source,
            Cli = cli,
            Model = model,
            Reasons = joined.Length <= MaxReasonsLength ? joined : joined[..MaxReasonsLength],
            TriageComplexity = triageComplexity,
            TriageTier = triageTier,
            TriageRisk = triageRisk,
            TriageConfidence = triageConfidence,
            RoutingDurationMs = Math.Max(0, routingDurationMs),
            Outcome = RoutingOutcome.Pending,
            CreatedUtc = DateTime.UtcNow,
        };
    }

    public void Complete(RoutingOutcome outcome, string? failureKind, long runDurationMs)
    {
        if (outcome == RoutingOutcome.Pending)
            throw new ArgumentException("Outcome must be a final state.", nameof(outcome));
        if (Outcome != RoutingOutcome.Pending)
            throw new InvalidOperationException(
                $"RoutingDecisionLog already completed as {Outcome}."
            );

        Outcome = outcome;
        FailureKind = failureKind;
        RunDurationMs = Math.Max(0, runDurationMs);
        CompletedUtc = DateTime.UtcNow;
    }
}
