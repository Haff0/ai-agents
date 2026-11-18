namespace Hrm.Worker;

/// <summary>
/// Hoãn một message chưa tới lượt chạy (đạt hạn mức đồng thời của project/tenant): đưa xuống cuối hàng đợi sau một khoảng chờ
/// tăng dần. Khác <see cref="RetryPolicy"/>: hoãn KHÔNG tính là lỗi và không bao giờ dead-letter, vì bản thân request không hỏng.
/// </summary>
public static class DeferPolicy
{
    public const string DeferHeader = "x-deferred-count";
    public const int DefaultBaseDelaySeconds = 2;
    public const int DefaultMaxDelaySeconds = 30;

    /// <summary>Số lần đã bị hoãn trước đó (0 với message chưa từng hoãn).</summary>
    public static int CountOf(IDictionary<string, object?>? headers) =>
        MessageHeaderCounter.Read(headers, DeferHeader);

    /// <summary>Thời gian chờ cho lần hoãn thứ <paramref name="deferredCount"/> (1 = lần đầu): base * 2^(n-1), tối đa max.</summary>
    public static TimeSpan DelayFor(
        int deferredCount,
        int baseDelaySeconds = DefaultBaseDelaySeconds,
        int maxDelaySeconds = DefaultMaxDelaySeconds
    )
    {
        var baseSeconds = Math.Max(0, baseDelaySeconds);
        var maxSeconds = Math.Max(baseSeconds, maxDelaySeconds);
        var exponent = Math.Clamp(deferredCount - 1, 0, 20);
        var seconds = Math.Min((long)baseSeconds << exponent, maxSeconds);
        return TimeSpan.FromSeconds(seconds);
    }
}
