namespace Hrm.Application.Abstractions.Messaging;

/// <summary>Một thông điệp đã serialize, sẵn sàng gửi lên broker (dùng cho Outbox và replay).</summary>
/// <param name="MessageId">Định danh bất biến (= EventId) để consumer khử trùng lặp qua Inbox.</param>
/// <param name="RoutingKey">Routing key trên exchange topic.</param>
/// <param name="Type">Tên kiểu sự kiện, ví dụ <c>WorkRequestCreatedEvent</c>.</param>
/// <param name="Payload">JSON của sự kiện.</param>
public sealed record OutboundMessage(
    Guid MessageId,
    string RoutingKey,
    string Type,
    string Payload,
    string? CorrelationId
);

/// <summary>
/// Gửi thông điệp thô tới broker và chỉ trả về khi broker đã xác nhận (publisher confirm).
/// Lỗi luôn được báo bằng <see cref="EventPublishException"/>, không bao giờ im lặng.
/// </summary>
public interface IMessagePublisher
{
    Task PublishAsync(OutboundMessage message, CancellationToken ct);
}

public enum PublishFailureKind
{
    /// <summary>Không kết nối được broker hoặc kết nối/kênh bị đóng giữa chừng.</summary>
    BrokerUnavailable,

    /// <summary>Broker không xác nhận kịp thời hạn.</summary>
    Timeout,

    /// <summary>Broker từ chối (nack).</summary>
    Rejected,

    /// <summary>Không queue nào nhận message (thiếu binding) nên broker trả lại.</summary>
    Unroutable,
}

/// <summary>Publish thất bại. Thông điệp chưa chắc chắn tới broker, người gọi phải thử lại (Outbox làm việc này).</summary>
public sealed class EventPublishException : Exception
{
    public EventPublishException(PublishFailureKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }

    public PublishFailureKind Kind { get; }

    /// <summary>true nếu lỗi ở mức hạ tầng (broker sập/chậm) nên dừng cả lô thay vì thử tiếp từng message.</summary>
    public bool IsInfrastructureFailure =>
        Kind is PublishFailureKind.BrokerUnavailable or PublishFailureKind.Timeout;
}
