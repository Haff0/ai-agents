using Microsoft.Extensions.Configuration;

namespace Hrm.Infrastructure.Messaging.Outbox;

/// <summary>Cấu hình mục <c>Outbox</c>.</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>false = không chạy OutboxDispatcher trong process này (vd. chỉ cho một process gửi).</summary>
    public bool Enabled { get; set; } = true;

    public int BatchSize { get; set; } = 50;

    public int PollIntervalMilliseconds { get; set; } = 500;

    /// <summary>Chờ khi lô lỗi hạ tầng (DB/broker) trước khi thử lại vòng lặp.</summary>
    public int ErrorDelaySeconds { get; set; } = 5;

    /// <summary>Backoff mỗi message sau lỗi publish: BaseSeconds * 2^(lần thử - 1), tối đa MaxBackoffSeconds.</summary>
    public int BackoffBaseSeconds { get; set; } = 1;

    public int MaxBackoffSeconds { get; set; } = 30;

    /// <summary>Số ngày giữ bản ghi Outbox đã gửi và bản ghi Inbox (ProcessedMessages) trước khi dọn.</summary>
    public int RetentionDays { get; set; } = 7;

    public int PurgeIntervalMinutes { get; set; } = 60;

    public TimeSpan PollInterval =>
        TimeSpan.FromMilliseconds(Math.Max(10, PollIntervalMilliseconds));
    public TimeSpan ErrorDelay => TimeSpan.FromSeconds(Math.Max(1, ErrorDelaySeconds));
    public TimeSpan Retention => TimeSpan.FromDays(Math.Max(1, RetentionDays));
    public TimeSpan PurgeInterval => TimeSpan.FromMinutes(Math.Max(1, PurgeIntervalMinutes));
    public int EffectiveBatchSize => Math.Clamp(BatchSize, 1, 1000);

    public static OutboxOptions From(IConfiguration configuration)
    {
        var options = new OutboxOptions();
        configuration.GetSection(SectionName).Bind(options);
        return options;
    }

    public TimeSpan BackoffFor(int attempts)
    {
        var exponent = Math.Clamp(attempts - 1, 0, 20);
        var seconds = Math.Min(
            (double)Math.Max(0, MaxBackoffSeconds),
            Math.Max(1, BackoffBaseSeconds) * Math.Pow(2, exponent)
        );
        return TimeSpan.FromSeconds(seconds);
    }
}
