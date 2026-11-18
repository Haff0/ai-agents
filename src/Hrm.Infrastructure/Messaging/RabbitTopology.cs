using RabbitMQ.Client;

namespace Hrm.Infrastructure.Messaging;

/// <summary>
/// Khai báo hạ tầng RabbitMQ (idempotent) mà cả API lẫn Worker cùng dùng, để hai phía không lệch tham số queue.
/// Mọi exchange/queue đều bền (durable); message được publish ở chế độ persistent.
///
///   hrm.events (topic) --workrequest.created--> hrm.worker  (Worker cạnh tranh, ack thủ công)
///   hrm.events.retry (direct) --> hrm.worker.retry.{10s|1m|10m}  (TTL, hết hạn tự quay về hrm.worker)
///   (default exchange) --> work.dlq  (xử lý tay: GET/POST /api/admin/dlq)
/// </summary>
public static class RabbitTopology
{
    public const string AttemptHeader = "x-retry-count";
    public const string DeadReasonHeader = "x-dead-reason";
    public const string DeadKindHeader = "x-dead-kind";
    public const string DeadUtcHeader = "x-dead-utc";
    public const string OriginalRoutingKeyHeader = "x-original-routing-key";

    public static async Task DeclareAsync(
        IChannel channel,
        RabbitOptions options,
        CancellationToken ct
    )
    {
        await channel.ExchangeDeclareAsync(
            options.Exchange,
            ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: ct
        );
        await channel.QueueDeclareAsync(
            options.Queue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: ct
        );
        await channel.QueueBindAsync(
            options.Queue,
            options.Exchange,
            options.RoutingKey,
            cancellationToken: ct
        );

        await channel.ExchangeDeclareAsync(
            options.RetryExchange,
            ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: ct
        );
        foreach (var delay in options.RetrySchedule.Distinct())
        {
            var queue = options.RetryQueueName(delay);
            await channel.QueueDeclareAsync(
                queue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: RetryQueueArguments(options, delay),
                cancellationToken: ct
            );
            await channel.QueueBindAsync(
                queue,
                options.RetryExchange,
                queue,
                cancellationToken: ct
            );
        }

        await channel.QueueDeclareAsync(
            options.DeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: ct
        );
    }

    /// <summary>
    /// Hết TTL thì message được dead-letter qua default exchange về thẳng queue làm việc,
    /// giữ nguyên header (kể cả số lần đã thử) và MessageId.
    /// </summary>
    public static Dictionary<string, object?> RetryQueueArguments(
        RabbitOptions options,
        TimeSpan delay
    ) =>
        new()
        {
            ["x-message-ttl"] = (int)delay.TotalMilliseconds,
            ["x-dead-letter-exchange"] = string.Empty,
            ["x-dead-letter-routing-key"] = options.Queue,
        };
}
