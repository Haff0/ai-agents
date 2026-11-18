using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Notifications;

/// <summary>
/// Một lần gửi một sự kiện tới một subscription (hàng outbox của thông báo). Được ghi cùng transaction với thay đổi
/// trạng thái WorkRequest; dispatcher nhận việc bằng cập nhật có điều kiện (<see cref="Version"/>) nên nhiều instance
/// không gửi trùng, và chết giữa chừng thì claim hết hạn rồi hàng được gửi lại (at-least-once, <see cref="EventId"/> ổn định).
/// </summary>
public sealed class NotificationDelivery : Entity<Guid>, ITenantScoped
{
    public const int MaxErrorLength = 2000;

    public Guid TenantId { get; private set; }
    public Guid SubscriptionId { get; private set; }

    /// <summary>Id sự kiện, chung cho mọi subscription và mọi lần thử: bên nhận dùng nó để khử trùng lặp.</summary>
    public Guid EventId { get; private set; }

    public Guid? WorkRequestId { get; private set; }
    public string EventType { get; private set; } = string.Empty;

    /// <summary>JSON gửi đi (chụp lúc phát sinh) nên các lần thử lại gửi cùng một nội dung.</summary>
    public string Payload { get; private set; } = string.Empty;

    public NotificationDeliveryStatus Status { get; private set; } =
        NotificationDeliveryStatus.Pending;

    /// <summary>Số lần đã nhận gửi (tăng ngay lúc claim để một dispatcher chết liên tục vẫn bị chặn bởi giới hạn thử).</summary>
    public int Attempts { get; private set; }

    public DateTime NextAttemptUtc { get; private set; }

    /// <summary>Đang được một dispatcher giữ tới thời điểm này; null/đã qua = có thể nhận.</summary>
    public DateTime? ClaimedUntilUtc { get; private set; }

    public int? LastStatusCode { get; private set; }
    public string? LastError { get; private set; }
    public DateTime CreatedUtc { get; private set; }

    /// <summary>Lúc chuyển sang trạng thái cuối (Delivered/DeadLetter/Cancelled).</summary>
    public DateTime? CompletedUtc { get; private set; }

    /// <summary>Token đồng thời lạc quan: đổi ở mỗi lần claim/ghi kết quả.</summary>
    public Guid Version { get; private set; } = Guid.NewGuid();

    private NotificationDelivery() { }

    public static NotificationDelivery Create(
        Guid id,
        Guid tenantId,
        Guid subscriptionId,
        Guid eventId,
        Guid? workRequestId,
        string eventType,
        string payload,
        DateTime nowUtc
    )
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Delivery id must not be empty.", nameof(id));
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        if (eventId == Guid.Empty)
            throw new ArgumentException("Event id must not be empty.", nameof(eventId));
        return new NotificationDelivery
        {
            Id = id,
            TenantId = tenantId,
            SubscriptionId = subscriptionId,
            EventId = eventId,
            WorkRequestId = workRequestId,
            EventType = eventType,
            Payload = payload,
            Status = NotificationDeliveryStatus.Pending,
            NextAttemptUtc = nowUtc,
            CreatedUtc = nowUtc,
        };
    }

    public bool IsDue(DateTime nowUtc) =>
        Status == NotificationDeliveryStatus.Pending
        && NextAttemptUtc <= nowUtc
        && (ClaimedUntilUtc is null || ClaimedUntilUtc < nowUtc);

    /// <summary>Nhận gửi: giữ hàng tới <paramref name="nowUtc"/> + <paramref name="duration"/> và tính một lần thử.</summary>
    public void Claim(DateTime nowUtc, TimeSpan duration)
    {
        EnsurePending();
        Attempts++;
        ClaimedUntilUtc = nowUtc + duration;
        Touch();
    }

    /// <summary>Nhả claim mà không tính lần thử (Worker đang tắt, chưa biết kết quả gửi).</summary>
    public void ReleaseClaim()
    {
        EnsurePending();
        Attempts = Math.Max(0, Attempts - 1);
        ClaimedUntilUtc = null;
        Touch();
    }

    public void MarkDelivered(DateTime nowUtc, int? statusCode)
    {
        EnsurePending();
        Status = NotificationDeliveryStatus.Delivered;
        LastStatusCode = statusCode;
        LastError = null;
        ClaimedUntilUtc = null;
        CompletedUtc = nowUtc;
        Touch();
    }

    public void MarkRetry(DateTime nextAttemptUtc, string error, int? statusCode)
    {
        EnsurePending();
        NextAttemptUtc = nextAttemptUtc;
        LastError = Truncate(error);
        LastStatusCode = statusCode;
        ClaimedUntilUtc = null;
        Touch();
    }

    public void MarkDeadLetter(DateTime nowUtc, string error, int? statusCode)
    {
        EnsurePending();
        Status = NotificationDeliveryStatus.DeadLetter;
        LastError = Truncate(error);
        LastStatusCode = statusCode;
        ClaimedUntilUtc = null;
        CompletedUtc = nowUtc;
        Touch();
    }

    public void MarkCancelled(DateTime nowUtc, string reason)
    {
        EnsurePending();
        Status = NotificationDeliveryStatus.Cancelled;
        LastError = Truncate(reason);
        ClaimedUntilUtc = null;
        CompletedUtc = nowUtc;
        Touch();
    }

    /// <summary>Gửi lại thủ công một hàng đã vào dead-letter: bắt đầu đếm lại số lần thử.</summary>
    public void Redeliver(DateTime nowUtc)
    {
        if (Status != NotificationDeliveryStatus.DeadLetter)
            throw new InvalidOperationException(
                $"Only DeadLetter deliveries can be redelivered (current: {Status})."
            );
        Status = NotificationDeliveryStatus.Pending;
        Attempts = 0;
        NextAttemptUtc = nowUtc;
        ClaimedUntilUtc = null;
        CompletedUtc = null;
        Touch();
    }

    private void EnsurePending()
    {
        if (Status != NotificationDeliveryStatus.Pending)
            throw new InvalidOperationException(
                $"NotificationDelivery {Id} is {Status}, not Pending."
            );
    }

    private static string Truncate(string text) =>
        text.Length <= MaxErrorLength ? text : text[..MaxErrorLength];

    private void Touch() => Version = Guid.NewGuid();
}
