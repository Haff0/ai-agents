namespace Hrm.Application.Abstractions.Tenancy;

/// <summary>Cố ghi dữ liệu của tenant khác (hoặc khi không có tenant). Là lỗi lập trình/tấn công, không phải lỗi người dùng.</summary>
public sealed class TenantIsolationException : InvalidOperationException
{
    public TenantIsolationException(string message)
        : base(message) { }
}
