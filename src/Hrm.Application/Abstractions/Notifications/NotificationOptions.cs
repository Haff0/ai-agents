namespace Hrm.Application.Abstractions.Notifications;

/// <summary>Cấu hình mục <c>Notifications</c> (plan 020). Mọi giá trị có mặc định an toàn; secret chỉ đặt qua biến môi trường.</summary>
public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>
    /// Khoá mã hoá URL đích và secret webhook khi lưu DB: base64 của đúng 32 byte (vd. <c>openssl rand -base64 32</c>).
    /// Thiếu → không tạo được subscription và dispatcher không gửi được (thay vì lưu secret ở dạng thô).
    /// </summary>
    public string? SecretKey { get; set; }

    /// <summary>Gốc URL công khai của API để dựng liên kết trong thông báo (vd. <c>https://hrm.example.com</c>). Trống = liên kết tương đối.</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>
    /// Allowlist host đích (rỗng = mọi host công khai). Mục dạng <c>example.com</c> khớp đúng host đó;
    /// <c>*.example.com</c> khớp mọi tên con của nó (không gồm chính <c>example.com</c>).
    /// </summary>
    public List<string> AllowedHosts { get; set; } = new();

    /// <summary>Số subscription tối đa do cùng một API key tạo (trong một tenant).</summary>
    public int MaxSubscriptionsPerApiKey { get; set; } = 20;

    /// <summary>Kích thước tối đa (byte) của body gửi đi.</summary>
    public int MaxPayloadBytes { get; set; } = 16 * 1024;

    public int MaxTitleLength { get; set; } = 200;

    /// <summary>Thời gian chờ tối đa cho một lần gọi HTTP (kết nối + phản hồi).</summary>
    public int RequestTimeoutSeconds { get; set; } = 10;

    /// <summary>Tổng số lần thử (kể cả lần đầu) trước khi vào dead-letter.</summary>
    public int MaxAttempts { get; set; } = 8;

    /// <summary>Backoff: <c>BackoffBaseSeconds * 2^(lần thử - 1)</c> (có jitter), tối đa <see cref="MaxBackoffSeconds"/>.</summary>
    public int BackoffBaseSeconds { get; set; } = 30;

    public int MaxBackoffSeconds { get; set; } = 3600;

    /// <summary>false = tiến trình này không chạy dispatcher (mặc định chỉ Worker gọi AddNotificationDispatcher).</summary>
    public bool DispatcherEnabled { get; set; } = true;

    /// <summary>Số luồng gửi song song trong một dispatcher.</summary>
    public int DispatcherConcurrency { get; set; } = 4;

    public int PollIntervalMilliseconds { get; set; } = 1000;

    /// <summary>Số ngày giữ hàng đã Delivered/DeadLetter/Cancelled trước khi dọn.</summary>
    public int RetentionDays { get; set; } = 14;

    public int PurgeIntervalMinutes { get; set; } = 60;

    public TimeSpan RequestTimeout =>
        TimeSpan.FromSeconds(Math.Clamp(RequestTimeoutSeconds, 1, 120));

    /// <summary>Thời gian một dispatcher giữ hàng khi đang gửi: đủ cho một lần gọi + ghi kết quả; quá hạn thì bị nhận lại.</summary>
    public TimeSpan ClaimDuration => RequestTimeout + TimeSpan.FromSeconds(30);

    public int EffectiveMaxAttempts => Math.Clamp(MaxAttempts, 1, 50);
    public int EffectiveConcurrency => Math.Clamp(DispatcherConcurrency, 1, 32);
    public int EffectiveMaxSubscriptions => Math.Max(1, MaxSubscriptionsPerApiKey);
    public int EffectiveMaxPayloadBytes => Math.Max(512, MaxPayloadBytes);
    public TimeSpan PollInterval =>
        TimeSpan.FromMilliseconds(Math.Max(10, PollIntervalMilliseconds));
    public TimeSpan Retention => TimeSpan.FromDays(Math.Max(1, RetentionDays));
    public TimeSpan PurgeInterval => TimeSpan.FromMinutes(Math.Max(1, PurgeIntervalMinutes));

    /// <summary>Thời gian chờ trước lần thử kế tiếp sau <paramref name="attempts"/> lần đã thử; <paramref name="jitter"/> ∈ [0,1).</summary>
    public TimeSpan BackoffFor(int attempts, double jitter)
    {
        var exponent = Math.Clamp(attempts - 1, 0, 20);
        var seconds = Math.Min(
            (double)Math.Max(1, MaxBackoffSeconds),
            Math.Max(1, BackoffBaseSeconds) * Math.Pow(2, exponent)
        );
        // Jitter trong [50%, 100%] của giá trị lũy thừa để nhiều subscription lỗi cùng lúc không dội lại cùng một nhịp.
        var factor = 0.5 + 0.5 * Math.Clamp(jitter, 0, 1);
        return TimeSpan.FromSeconds(seconds * factor);
    }
}
