using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Audit;

/// <summary>Kết quả của hành động được ghi trong <see cref="AuditEntry"/>.</summary>
public enum AuditOutcome
{
    /// <summary>Hành động đã xảy ra (kể cả huỷ/chuyển trạng thái do chính hệ thống thực hiện).</summary>
    Success,

    /// <summary>Hành động hoặc run kết thúc không thành công (ví dụ run Failed).</summary>
    Failed,

    /// <summary>Bị từ chối/chặn: xác thực, quyền, hoặc guardrail.</summary>
    Denied,
}

/// <summary>Loại chủ thể thực hiện hành động. Tách khỏi <see cref="AuditEntry.ActorId"/> để một API key tên "worker" không giả được Worker.</summary>
public static class AuditActorTypes
{
    public const string ApiKey = "apikey";
    public const string Worker = "worker";
    public const string System = "system";
    public const string Anonymous = "anonymous";
}

/// <summary>
/// Một dòng nhật ký kiểm toán (plan 025): AI/ai đó làm gì, lúc nào, kết quả ra sao. Bất biến sau khi tạo (setter riêng tư,
/// không có phương thức đổi) và chỉ-thêm ở mọi tầng ứng dụng: không repository nào có update/delete.
/// Chỉ lưu ID/tham chiếu; <see cref="MetadataJson"/> đã qua bộ làm sạch (không chứa giá trị secret).
/// </summary>
public sealed class AuditEntry : Entity<Guid>, ITenantScoped
{
    public const int MaxActorTypeLength = 32;
    public const int MaxActorIdLength = 200;
    public const int MaxActionLength = 100;
    public const int MaxTargetTypeLength = 64;
    public const int MaxTargetIdLength = 200;
    public const int MaxCorrelationIdLength = 200;
    public const int MaxMetadataLength = 4000;

    /// <summary>
    /// Tenant của hành động. <see cref="Guid.Empty"/> = không xác định được tenant (request chưa xác thực): chỉ ngữ cảnh hệ thống
    /// đọc được, không tenant nào thấy trong <c>GET /api/audit</c>.
    /// </summary>
    public Guid TenantId { get; private set; }

    /// <summary>Số thứ tự thêm vào do DB cấp (tăng dần): thứ tự thật của nhật ký, dùng làm con trỏ phân trang.</summary>
    public long Sequence { get; private set; }

    public DateTime OccurredUtc { get; private set; }
    public string ActorType { get; private set; } = string.Empty;
    public string ActorId { get; private set; } = string.Empty;

    /// <summary>Tên hành động dạng <c>nhóm.động_từ</c>, vd. <c>workrequest.cancel</c> (xem <c>AuditActions</c>).</summary>
    public string Action { get; private set; } = string.Empty;

    public string TargetType { get; private set; } = string.Empty;
    public string? TargetId { get; private set; }
    public AuditOutcome Outcome { get; private set; }
    public string? CorrelationId { get; private set; }

    /// <summary>JSON object phẳng đã làm sạch; null = không có metadata.</summary>
    public string? MetadataJson { get; private set; }

    private AuditEntry() { }

    /// <summary>
    /// Tạo dòng mới. Chuỗi quá dài bị cắt (ghi audit không bao giờ được làm hỏng hành động chính); thiếu action/actor là lỗi lập trình.
    /// </summary>
    public static AuditEntry Create(
        Guid tenantId,
        DateTime occurredUtc,
        string actorType,
        string actorId,
        string action,
        string targetType,
        string? targetId,
        AuditOutcome outcome,
        string? correlationId = null,
        string? metadataJson = null,
        Guid? id = null
    )
    {
        if (string.IsNullOrWhiteSpace(action))
            throw new ArgumentException("Action is required.", nameof(action));
        if (string.IsNullOrWhiteSpace(actorType))
            throw new ArgumentException("Actor type is required.", nameof(actorType));
        if (string.IsNullOrWhiteSpace(actorId))
            throw new ArgumentException("Actor id is required.", nameof(actorId));
        if (!Enum.IsDefined(outcome))
            throw new ArgumentOutOfRangeException(nameof(outcome));
        if (metadataJson is { Length: > MaxMetadataLength })
            throw new ArgumentException(
                $"Metadata must be at most {MaxMetadataLength} characters.",
                nameof(metadataJson)
            );

        return new AuditEntry
        {
            Id = id ?? Guid.NewGuid(),
            TenantId = tenantId,
            OccurredUtc =
                occurredUtc.Kind == DateTimeKind.Utc ? occurredUtc : occurredUtc.ToUniversalTime(),
            ActorType = Fit(actorType, MaxActorTypeLength)!,
            ActorId = Fit(actorId, MaxActorIdLength)!,
            Action = Fit(action, MaxActionLength)!,
            TargetType = Fit(
                string.IsNullOrWhiteSpace(targetType) ? "unknown" : targetType,
                MaxTargetTypeLength
            )!,
            TargetId = Fit(targetId, MaxTargetIdLength),
            Outcome = outcome,
            CorrelationId = Fit(correlationId, MaxCorrelationIdLength),
            MetadataJson = string.IsNullOrWhiteSpace(metadataJson) ? null : metadataJson,
        };
    }

    private static string? Fit(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        return value.Length <= max ? value : value[..max];
    }
}
