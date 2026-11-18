namespace Hrm.Application.Abstractions;

/// <summary>
/// Request đã bị bên khác (Worker khác, API, reaper) thay đổi giữa lúc đọc và lúc ghi. Repository đã bỏ mọi thực thể
/// đang theo dõi, nên người gọi chỉ cần đọc lại rồi quyết định lại.
/// </summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException(string message, Exception? inner = null)
        : base(message, inner) { }
}
