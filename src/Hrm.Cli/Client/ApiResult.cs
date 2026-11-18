namespace Hrm.Cli.Client;

public enum ApiErrorKind
{
    /// <summary>401/403: thiếu hoặc sai API key, hoặc key không đủ quyền.</summary>
    Unauthorized,
    NotFound,

    /// <summary>409: chuyển trạng thái không hợp lệ (ví dụ huỷ request đã xong).</summary>
    Conflict,

    /// <summary>400/422: tham số bị server từ chối.</summary>
    BadRequest,
    RateLimited,

    /// <summary>5xx.</summary>
    Server,

    /// <summary>Không kết nối được, mất kết nối hoặc quá thời gian chờ.</summary>
    Network,

    /// <summary>Phản hồi không đúng hợp đồng (ví dụ HTML thay vì JSON).</summary>
    Unexpected,
}

/// <summary>Lỗi đã được chuyển thành thông báo dễ hiểu; <see cref="Message"/> không bao giờ chứa API key.</summary>
public sealed record ApiError(
    ApiErrorKind Kind,
    string Message,
    int? StatusCode = null,
    TimeSpan? RetryAfter = null,
    string? ErrorCode = null,
    string? TraceId = null
)
{
    /// <summary>Lỗi tạm thời: đáng thử lại (kết nối lại SSE, polling).</summary>
    public bool IsRetryable =>
        Kind is ApiErrorKind.Network or ApiErrorKind.Server or ApiErrorKind.RateLimited;
}

/// <summary>Kết quả một lời gọi API: hoặc <see cref="Value"/> (kèm JSON gốc <see cref="Raw"/> để in <c>--json</c>) hoặc <see cref="Error"/>.</summary>
public sealed class ApiResult<T>
{
    private ApiResult(T? value, string? raw, ApiError? error)
    {
        Value = value;
        Raw = raw;
        Error = error;
    }

    public T? Value { get; }

    /// <summary>Nội dung JSON server trả về, giữ nguyên để không mất trường mà client chưa biết.</summary>
    public string? Raw { get; }

    public ApiError? Error { get; }

    public bool IsSuccess => Error is null;

    public static ApiResult<T> Ok(T value, string raw) => new(value, raw, null);

    public static ApiResult<T> Fail(ApiError error) => new(default, null, error);
}
