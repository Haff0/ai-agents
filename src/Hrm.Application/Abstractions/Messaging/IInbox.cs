namespace Hrm.Application.Abstractions.Messaging;

/// <summary>
/// Hộp thư đến (Inbox) giúp consumer idempotent trên nền at-least-once: message đã xử lý xong (theo MessageId + tên consumer)
/// thì lần giao lại bị bỏ qua. Chỉ đánh dấu SAU khi xử lý thành công; lỗi thì không đánh dấu để thử lại được.
/// </summary>
public interface IInbox
{
    Task<bool> HasProcessedAsync(Guid messageId, string consumer, CancellationToken ct);

    /// <returns>true nếu lần này ghi nhận; false nếu đã có (một consumer khác vừa xử lý xong).</returns>
    Task<bool> TryMarkProcessedAsync(Guid messageId, string consumer, CancellationToken ct);
}
