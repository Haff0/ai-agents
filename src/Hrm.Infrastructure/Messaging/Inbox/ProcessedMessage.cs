namespace Hrm.Infrastructure.Messaging.Inbox;

/// <summary>Dấu vết "message này đã được consumer này xử lý xong" (Inbox pattern).</summary>
public sealed class ProcessedMessage
{
    public Guid MessageId { get; set; }

    /// <summary>Tên consumer logic (một message có thể được nhiều consumer khác nhau xử lý độc lập).</summary>
    public string Consumer { get; set; } = string.Empty;

    public DateTime ProcessedUtc { get; set; }
}
