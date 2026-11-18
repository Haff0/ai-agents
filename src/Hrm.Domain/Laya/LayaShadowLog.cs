using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Laya;

/// <summary>
/// Ghi lại dự đoán của Laya (shadow mode) song song với LlmComplexityTriage.
/// Dùng để build dataset fine-tune: InputHash là khoá join với RoutingDecisionLogs.
/// </summary>
public sealed class LayaShadowLog : Entity<Guid>, ITenantScoped
{
    public const int MaxTitleLength = 500;
    public const int MaxDescriptionLength = 2000;
    public const int HashLength = 64;
    public const int MaxVersionLength = 64;

    public Guid TenantId { get; private set; } = DefaultIds.TenantId;

    /// <summary>SHA-256 hex của (Title + Description + sorted files) — khoá join với RoutingDecisionLogs.</summary>
    public string InputHash { get; private set; } = string.Empty;

    public string InputTitle { get; private set; } = string.Empty;
    public string InputDescription { get; private set; } = string.Empty;

    /// <summary>Tier Laya dự đoán (T1–T4). Null khi Laya không available.</summary>
    public string? LayaTier { get; private set; }
    public double? LayaConfidence { get; private set; }
    public string? LayaRisk { get; private set; }
    public int? LayaComplexity { get; private set; }

    /// <summary>Thời gian Laya phản hồi (ms). 0 khi không available.</summary>
    public long LayaDurationMs { get; private set; }
    public bool LayaAvailable { get; private set; }

    /// <summary>
    /// Version của model Laya đang chạy khi ghi log này.
    /// "base" = chưa fine-tune; "v1", "v2",... = checkpoint sau mỗi lần fine-tune.
    /// Dùng để so sánh accuracy giữa các phiên bản.
    /// </summary>
    public string ModelVersion { get; private set; } = "base";

    /// <summary>Tier LLM triage chọn (ground truth tạm thời — tier thực tế xác nhận qua RoutingDecisionLog.Outcome).</summary>
    public string LlmTier { get; private set; } = string.Empty;
    public double? LlmConfidence { get; private set; }

    public DateTime CreatedUtc { get; private set; }

    private LayaShadowLog() { }

    public static LayaShadowLog Create(
        string inputHash,
        string inputTitle,
        string inputDescription,
        string? layaTier,
        double? layaConfidence,
        string? layaRisk,
        int? layaComplexity,
        long layaDurationMs,
        bool layaAvailable,
        string llmTier,
        double? llmConfidence,
        string modelVersion = "base",
        Guid? tenantId = null
    )
    {
        return new LayaShadowLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId ?? DefaultIds.TenantId,
            InputHash = inputHash[..Math.Min(inputHash.Length, HashLength)],
            InputTitle = inputTitle[..Math.Min(inputTitle.Length, MaxTitleLength)],
            InputDescription = inputDescription[
                ..Math.Min(inputDescription.Length, MaxDescriptionLength)
            ],
            LayaTier = layaTier,
            LayaConfidence = layaConfidence,
            LayaRisk = layaRisk,
            LayaComplexity = layaComplexity,
            LayaDurationMs = Math.Max(0, layaDurationMs),
            LayaAvailable = layaAvailable,
            ModelVersion = modelVersion[..Math.Min(modelVersion.Length, MaxVersionLength)],
            LlmTier = llmTier,
            LlmConfidence = llmConfidence,
            CreatedUtc = DateTime.UtcNow,
        };
    }
}
