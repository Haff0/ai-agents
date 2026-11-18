using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Notifications;

/// <summary>
/// Đăng ký nhận thông báo gửi ra ngoài (plan 020). URL đích và secret HMAC được lưu dạng đã mã hoá
/// (<see cref="UrlProtected"/>, <see cref="SecretProtected"/>): Slack/Teams nhúng token ngay trong URL nên URL cũng là bí mật.
/// Domain chỉ giữ chuỗi mờ; việc mã hoá/giải mã thuộc tầng Application/Infrastructure.
/// </summary>
public sealed class NotificationSubscription : AggregateRoot<Guid>, ITenantScoped
{
    public const int MaxNameLength = 100;
    public const int MaxUrlLength = 2000;

    public Guid TenantId { get; private set; }

    /// <summary>null = mọi project của tenant; có giá trị = chỉ request thuộc project đó.</summary>
    public Guid? ProjectId { get; private set; }

    public NotificationChannelKind Kind { get; private set; }
    public string? Name { get; private set; }

    /// <summary>Host của URL đích (không bí mật): để hiển thị và chẩn đoán mà không phải giải mã URL.</summary>
    public string UrlHost { get; private set; } = string.Empty;

    public string UrlProtected { get; private set; } = string.Empty;

    /// <summary>Chỉ có với <see cref="NotificationChannelKind.Webhook"/> (Slack/Teams không ký).</summary>
    public string? SecretProtected { get; private set; }

    /// <summary>Danh sách <see cref="NotificationEventType"/> phân tách bằng dấu phẩy (đọc bằng <see cref="GetEventTypes"/>).</summary>
    public string EventTypes { get; private set; } = string.Empty;

    /// <summary>Chủ thể (tên API key) đã tạo; dùng để giới hạn số subscription mỗi key.</summary>
    public string CreatedBy { get; private set; } = string.Empty;

    public DateTime CreatedUtc { get; private set; }

    private NotificationSubscription() { }

    public static NotificationSubscription Create(
        Guid id,
        Guid tenantId,
        Guid? projectId,
        NotificationChannelKind kind,
        string? name,
        string urlHost,
        string urlProtected,
        string? secretProtected,
        IEnumerable<NotificationEventType> eventTypes,
        string createdBy,
        DateTime nowUtc
    )
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Subscription id must not be empty.", nameof(id));
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        if (projectId == Guid.Empty)
            throw new ArgumentException("Project id must not be empty.", nameof(projectId));
        if (string.IsNullOrWhiteSpace(urlHost))
            throw new ArgumentException("Url host is required.", nameof(urlHost));
        if (string.IsNullOrWhiteSpace(urlProtected))
            throw new ArgumentException("Url is required.", nameof(urlProtected));

        var types = eventTypes.Distinct().OrderBy(x => x).ToList();
        if (types.Count == 0)
            throw new ArgumentException("At least one event type is required.", nameof(eventTypes));

        var trimmed = name?.Trim();
        return new NotificationSubscription
        {
            Id = id,
            TenantId = tenantId,
            ProjectId = projectId,
            Kind = kind,
            Name = string.IsNullOrEmpty(trimmed) ? null : trimmed,
            UrlHost = urlHost,
            UrlProtected = urlProtected,
            SecretProtected = kind == NotificationChannelKind.Webhook ? secretProtected : null,
            EventTypes = string.Join(',', types.Select(t => t.ToString())),
            CreatedBy = createdBy,
            CreatedUtc = nowUtc,
        };
    }

    public IReadOnlyList<NotificationEventType> GetEventTypes() =>
        EventTypes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s =>
                Enum.TryParse<NotificationEventType>(s, out var t)
                    ? (NotificationEventType?)t
                    : null
            )
            .Where(t => t is not null)
            .Select(t => t!.Value)
            .ToList();

    /// <summary>Subscription có nhận sự kiện <paramref name="type"/> của request thuộc (tenant, project) này không.</summary>
    public bool Matches(Guid tenantId, Guid projectId, NotificationEventType type) =>
        TenantId == tenantId
        && (ProjectId is null || ProjectId == projectId)
        && GetEventTypes().Contains(type);
}
