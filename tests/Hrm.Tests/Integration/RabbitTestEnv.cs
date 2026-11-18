using Hrm.Infrastructure.Messaging;
using RabbitMQ.Client;

namespace Hrm.Tests.Integration;

/// <summary>Tài nguyên RabbitMQ riêng cho từng test (tên ngẫu nhiên) để không đụng queue thật của môi trường dev.</summary>
internal static class RabbitTestEnv
{
    public const string HostEnv = "HRM_TEST_RABBIT_HOST";

    public static RabbitOptions NewOptions(string retryDelays = "1s")
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        return new RabbitOptions
        {
            Host = Environment.GetEnvironmentVariable(HostEnv)!,
            Exchange = $"hrm.test.{suffix}",
            Queue = $"hrm.test.{suffix}.work",
            RetryExchange = $"hrm.test.{suffix}.retry",
            DeadLetterQueue = $"hrm.test.{suffix}.dlq",
            RetryDelays = retryDelays,
            PublishConfirmTimeoutSeconds = 10,
        };
    }

    public static async Task<IConnection> ConnectAsync(RabbitOptions o) =>
        await new ConnectionFactory
        {
            HostName = o.Host,
            Port = o.Port,
            UserName = o.User,
            Password = o.Pass,
            VirtualHost = o.VHost,
        }.CreateConnectionAsync("hrm-test");

    public static async Task<BasicGetResult?> WaitForMessageAsync(
        IChannel ch,
        string queue,
        TimeSpan timeout
    )
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var got = await ch.BasicGetAsync(queue, autoAck: false);
            if (got is not null)
                return got;
            await Task.Delay(100);
        }
        return null;
    }

    public static async Task CleanupAsync(RabbitOptions o)
    {
        await using var conn = await ConnectAsync(o);
        await using var ch = await conn.CreateChannelAsync();
        foreach (var delay in o.RetrySchedule)
        {
            try
            {
                await ch.QueueDeleteAsync(o.RetryQueueName(delay));
            }
            catch
            { /* chưa tạo */
            }
        }
        foreach (var q in new[] { o.Queue, o.DeadLetterQueue })
        {
            try
            {
                await ch.QueueDeleteAsync(q);
            }
            catch
            { /* chưa tạo */
            }
        }
        foreach (var x in new[] { o.Exchange, o.RetryExchange })
        {
            try
            {
                await ch.ExchangeDeleteAsync(x);
            }
            catch
            { /* chưa tạo */
            }
        }
    }
}
