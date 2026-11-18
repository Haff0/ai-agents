using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Hrm.Infrastructure.Messaging;

/// <summary>Cấu hình RabbitMQ dùng chung cho API (publisher) và Worker (consumer), đọc từ mục <c>Rabbit</c>.</summary>
public sealed class RabbitOptions
{
    public const string SectionName = "Rabbit";

    public string Host { get; set; } = "rabbitmq";
    public int Port { get; set; } = 5672;
    public string User { get; set; } = "guest";
    public string Pass { get; set; } = "guest";
    public string VHost { get; set; } = "/";

    /// <summary>Exchange topic bền chứa mọi sự kiện nghiệp vụ.</summary>
    public string Exchange { get; set; } = "hrm.events";

    /// <summary>Queue bền mà các Worker cạnh tranh nhau để lấy việc.</summary>
    public string Queue { get; set; } = "hrm.worker";

    public string RoutingKey { get; set; } = "workrequest.created";
    public string CancelRoutingKey { get; set; } = "workrequest.cancelrequested";

    /// <summary>Exchange direct cho các queue thử lại theo TTL.</summary>
    public string RetryExchange { get; set; } = "hrm.events.retry";

    /// <summary>Hàng chờ xử lý tay: message lỗi vĩnh viễn hoặc hết số lần thử.</summary>
    public string DeadLetterQueue { get; set; } = "work.dlq";

    /// <summary>Backoff giữa các lần thử lại, phân tách bằng dấu phẩy: <c>10s,1m,10m</c> (đơn vị s/m/h; số trần = giây).</summary>
    public string RetryDelays { get; set; } = "10s,1m,10m";

    /// <summary>Tổng số lần xử lý tối đa (gồm lần đầu). Mặc định = số mốc backoff + 1.</summary>
    public int? MaxDeliveryAttempts { get; set; }

    public int PublishConfirmTimeoutSeconds { get; set; } = 10;

    /// <summary>Hoãn message chưa tới lượt chạy (hạn mức đồng thời, plan 015): base * 2^(lần-1) giây, tối đa <see cref="DeferMaxDelaySeconds"/>.</summary>
    public int DeferDelaySeconds { get; set; } = 2;

    public int DeferMaxDelaySeconds { get; set; } = 30;

    public TimeSpan PublishConfirmTimeout =>
        TimeSpan.FromSeconds(Math.Max(1, PublishConfirmTimeoutSeconds));

    public IReadOnlyList<TimeSpan> RetrySchedule => ParseDelays(RetryDelays);

    public int EffectiveMaxAttempts => Math.Max(1, MaxDeliveryAttempts ?? RetrySchedule.Count + 1);

    /// <summary>Đọc mục <c>Rabbit</c>; giá trị rỗng quay về mặc định (docker-compose hay truyền biến rỗng).</summary>
    public static RabbitOptions From(IConfiguration configuration)
    {
        var options = new RabbitOptions();
        configuration.GetSection(SectionName).Bind(options);
        var d = new RabbitOptions();
        options.Host = Or(options.Host, d.Host);
        options.User = Or(options.User, d.User);
        options.Pass = Or(options.Pass, d.Pass);
        options.VHost = Or(options.VHost, d.VHost);
        options.Exchange = Or(options.Exchange, d.Exchange);
        options.Queue = Or(options.Queue, d.Queue);
        options.RoutingKey = Or(options.RoutingKey, d.RoutingKey);
        options.CancelRoutingKey = Or(options.CancelRoutingKey, d.CancelRoutingKey);
        options.RetryExchange = Or(options.RetryExchange, d.RetryExchange);
        options.DeadLetterQueue = Or(options.DeadLetterQueue, d.DeadLetterQueue);
        options.RetryDelays = Or(options.RetryDelays, d.RetryDelays);
        if (options.Port <= 0)
            options.Port = d.Port;
        return options;
    }

    /// <summary>Tên queue thử lại ứng với một mốc backoff, ví dụ <c>hrm.worker.retry.10s</c>.</summary>
    public string RetryQueueName(TimeSpan delay) => $"{Queue}.retry.{FormatDelay(delay)}";

    /// <summary>Mốc backoff cho lần thử lại thứ <paramref name="retryNumber"/> (bắt đầu từ 1); vượt danh sách thì dùng mốc cuối.</summary>
    public TimeSpan DelayForRetry(int retryNumber)
    {
        var schedule = RetrySchedule;
        if (schedule.Count == 0)
            return TimeSpan.Zero;
        return schedule[Math.Clamp(retryNumber - 1, 0, schedule.Count - 1)];
    }

    /// <summary>
    /// Chọn mốc backoff (một retry queue đã khai báo) nhỏ nhất không ngắn hơn <paramref name="desired"/>; dài hơn tất cả thì dùng mốc dài nhất.
    /// Dùng để hoãn message mà không giữ chỗ prefetch của consumer.
    /// </summary>
    public TimeSpan PickRetryTier(TimeSpan desired)
    {
        var schedule = RetrySchedule;
        if (schedule.Count == 0)
            return desired;
        foreach (var tier in schedule.OrderBy(t => t))
        {
            if (tier >= desired)
                return tier;
        }
        return schedule.Max();
    }

    public static IReadOnlyList<TimeSpan> ParseDelays(string text)
    {
        var result = new List<TimeSpan>();
        foreach (
            var raw in text.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
        )
        {
            var unit = raw[^1];
            var multiplier = unit switch
            {
                's' => 1,
                'm' => 60,
                'h' => 3600,
                _ => 1,
            };
            var number = char.IsDigit(unit) ? raw : raw[..^1];
            if (
                !int.TryParse(
                    number,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var value
                )
                || value <= 0
            )
                throw new FormatException(
                    $"Rabbit:RetryDelays không hợp lệ: '{raw}' (ví dụ hợp lệ: 10s,1m,10m)."
                );
            result.Add(TimeSpan.FromSeconds((long)value * multiplier));
        }
        return result;
    }

    public static string FormatDelay(TimeSpan delay)
    {
        var seconds = (long)delay.TotalSeconds;
        if (seconds % 3600 == 0)
            return $"{seconds / 3600}h";
        if (seconds % 60 == 0)
            return $"{seconds / 60}m";
        return $"{seconds}s";
    }

    private static string Or(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
