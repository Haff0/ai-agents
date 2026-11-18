using Hrm.Contracts.Events;
using Hrm.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;
using RabbitMQ.Client;

namespace Hrm.Tests.Integration;

/// <summary>Chạy trên RabbitMQ thật; cần biến HRM_TEST_RABBIT_HOST (user/pass mặc định guest/guest).</summary>
public class RabbitMqIntegrationTests
{
    private const string Env = RabbitTestEnv.HostEnv;

    [IntegrationFact(Env)]
    public async Task Publish_toi_exchange_topic_va_nhan_lai_qua_routing_key()
    {
        var o = RabbitTestEnv.NewOptions();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Rabbit:Host"] = o.Host,
                    ["Rabbit:Exchange"] = o.Exchange,
                    // Queue/retry/dlq riêng cho test để không làm bẩn queue thật của môi trường dev.
                    ["Rabbit:Queue"] = o.Queue,
                    ["Rabbit:RetryExchange"] = o.RetryExchange,
                    ["Rabbit:DeadLetterQueue"] = o.DeadLetterQueue,
                    ["Rabbit:RetryDelays"] = o.RetryDelays,
                }
            )
            .Build();

        try
        {
            await using var bus = new RabbitMqEventBus(config);
            await using var conn = await RabbitTestEnv.ConnectAsync(o);
            await using var ch = await conn.CreateChannelAsync();

            // Khai báo trước (idempotent với khai báo của bus) để bind queue tạm trước khi publish.
            await ch.ExchangeDeclareAsync(
                o.Exchange,
                ExchangeType.Topic,
                durable: true,
                autoDelete: false
            );
            var q = await ch.QueueDeclareAsync(
                queue: "",
                durable: false,
                exclusive: true,
                autoDelete: true
            );
            await ch.QueueBindAsync(q.QueueName, o.Exchange, "workrequest.created");

            var evt = new WorkRequestCreatedEvent(
                Guid.NewGuid(),
                DateTime.UtcNow,
                "corr-1",
                Guid.NewGuid(),
                "title"
            );
            await bus.PublishAsync(evt, default);

            var got = await RabbitTestEnv.WaitForMessageAsync(
                ch,
                q.QueueName,
                TimeSpan.FromSeconds(5)
            );

            Assert.NotNull(got);
            Assert.Equal("corr-1", got!.BasicProperties.CorrelationId);
        }
        finally
        {
            await RabbitTestEnv.CleanupAsync(o);
        }
    }
}
