namespace Hrm.Infrastructure.Messaging.Outbox;

/// <summary>Một sự kiện chờ gửi, ghi cùng transaction với thay đổi nghiệp vụ (Outbox pattern).</summary>
public sealed class OutboxMessage
{
    /// <summary>= EventId của sự kiện = MessageId trên broker; consumer dùng nó để khử trùng lặp (Inbox).</summary>
    public Guid Id { get; set; }

    public string Type { get; set; } = string.Empty;
    public string RoutingKey { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string? CorrelationId { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary>null = chưa gửi. Có giá trị = broker đã xác nhận (publisher confirm).</summary>
    public DateTime? ProcessedUtc { get; set; }

    public int Attempts { get; set; }

    /// <summary>Không gửi trước thời điểm này (backoff sau lỗi).</summary>
    public DateTime NextAttemptUtc { get; set; }

    public string? LastError { get; set; }
}
