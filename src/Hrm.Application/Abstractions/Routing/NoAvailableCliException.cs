namespace Hrm.Application.Abstractions.Routing;

/// <summary>Không tier nào trỏ tới AI CLI khả dụng (preflight báo thiếu hết). Thông điệp không chứa secret.</summary>
public sealed class NoAvailableCliException : InvalidOperationException
{
    public NoAvailableCliException(string message)
        : base(message) { }
}
