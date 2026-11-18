namespace Hrm.Worker;

/// <summary>Giới hạn số lần xử lý lại một message; quá giới hạn thì đưa vào dead-letter queue.</summary>
public static class RetryPolicy
{
    public const string RetryHeader = "x-retry-count";

    /// <summary>Tổng số lần xử lý (lần đầu + 3 lần thử lại theo backoff 10s/1m/10m).</summary>
    public const int DefaultMaxAttempts = 4;

    /// <summary>Số lần đã thử trước đó (0 với message mới), đọc từ header.</summary>
    public static int AttemptOf(IDictionary<string, object?>? headers) =>
        MessageHeaderCounter.Read(headers, RetryHeader);

    /// <param name="attempt">Số lần đã thử trước đó, tính cả lần vừa lỗi (0 = lần đầu).</param>
    public static bool ShouldRetry(int attempt, int maxAttempts) =>
        attempt >= 0 && attempt < Math.Max(1, maxAttempts) - 1;
}
