namespace Hrm.Application.Abstractions.Messaging;

/// <summary>Một message trong hàng chờ xử lý tay (DLQ), kèm lý do bị đưa vào.</summary>
public sealed record DeadLetterEntry(
    string MessageId,
    Guid? WorkRequestId,
    string? EventType,
    string? Reason,
    string? Kind,
    int Attempts,
    DateTime? DeadLetteredUtc,
    string? OriginalRoutingKey,
    string? CorrelationId,
    string BodyPreview,
    Guid? TenantId = null
);

/// <summary>Message đã lấy ra khỏi DLQ để xử lý; chưa <see cref="AckAsync"/> thì vẫn còn trong DLQ.</summary>
public interface IDeadLetterMessage : IAsyncDisposable
{
    DeadLetterEntry Entry { get; }
    string Body { get; }

    /// <summary>Xoá khỏi DLQ (đã phát lại hoặc bỏ).</summary>
    Task AckAsync(CancellationToken ct);

    /// <summary>Trả lại DLQ nguyên trạng.</summary>
    Task RequeueAsync(CancellationToken ct);
}

/// <summary>Không truy cập được DLQ (broker sập/từ chối); API quản trị trả 503 thay vì 500.</summary>
public sealed class DeadLetterQueueUnavailableException : Exception
{
    public DeadLetterQueueUnavailableException(string message, Exception? inner = null)
        : base(message, inner) { }
}

public interface IDeadLetterQueue
{
    /// <summary>Xem trước (không làm mất message) tối đa <paramref name="max"/> mục.</summary>
    Task<IReadOnlyList<DeadLetterEntry>> ListAsync(int max, CancellationToken ct);

    /// <summary>Lấy một message theo MessageId; null nếu không có.</summary>
    Task<IDeadLetterMessage?> TakeAsync(string messageId, CancellationToken ct);
}
