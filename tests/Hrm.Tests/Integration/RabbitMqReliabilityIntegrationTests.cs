using System.Text;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Contracts.Events;
using Hrm.Infrastructure.Messaging;
using RabbitMQ.Client;

namespace Hrm.Tests.Integration;

/// <summary>
/// Chạy trên RabbitMQ thật (cần HRM_TEST_RABBIT_HOST). Mỗi test dùng exchange/queue tên ngẫu nhiên.
/// Không chạy được trong môi trường phát triển không có broker nên tự Skip; CI job "integration" chạy thật.
/// </summary>
public class RabbitMqReliabilityIntegrationTests
{
    private const string Env = RabbitTestEnv.HostEnv;

    [IntegrationFact(Env)]
    public async Task Publish_co_confirm_toi_queue_lam_viec_ben_vung_voi_message_persistent()
    {
        var o = RabbitTestEnv.NewOptions();
        try
        {
            await using var bus = RabbitMqEventBus.Create(o);
            var evt = new WorkRequestCreatedEvent(
                Guid.NewGuid(),
                DateTime.UtcNow,
                "corr-9",
                Guid.NewGuid(),
                "title"
            );

            // Publisher tự khai báo topology nên queue làm việc nhận được kể cả khi chưa có Worker nào chạy.
            await bus.PublishAsync(evt, default);

            await using var conn = await RabbitTestEnv.ConnectAsync(o);
            await using var ch = await conn.CreateChannelAsync();
            var got = await RabbitTestEnv.WaitForMessageAsync(ch, o.Queue, TimeSpan.FromSeconds(5));

            Assert.NotNull(got);
            Assert.Equal(evt.EventId.ToString(), got!.BasicProperties.MessageId);
            Assert.Equal("corr-9", got.BasicProperties.CorrelationId);
            Assert.Equal(DeliveryModes.Persistent, got.BasicProperties.DeliveryMode);
            Assert.Contains(
                evt.WorkRequestId.ToString(),
                Encoding.UTF8.GetString(got.Body.ToArray())
            );
            await ch.BasicAckAsync(got.DeliveryTag, false);
        }
        finally
        {
            await RabbitTestEnv.CleanupAsync(o);
        }
    }

    [IntegrationFact(Env)]
    public async Task Routing_key_khong_co_queue_bi_tra_lai_thanh_loi_Unroutable()
    {
        var o = RabbitTestEnv.NewOptions();
        try
        {
            await using var bus = RabbitMqEventBus.Create(o);
            var msg = new OutboundMessage(
                Guid.NewGuid(),
                "khong.co.binding",
                "Unknown",
                "{}",
                null
            );

            var ex = await Assert.ThrowsAsync<EventPublishException>(() =>
                bus.PublishAsync(msg, default)
            );

            Assert.Equal(PublishFailureKind.Unroutable, ex.Kind);
        }
        finally
        {
            await RabbitTestEnv.CleanupAsync(o);
        }
    }

    [IntegrationFact(Env)]
    public async Task Topology_khai_bao_lap_lai_khong_loi_va_tao_du_retry_queue_va_dlq()
    {
        var o = RabbitTestEnv.NewOptions("1s,2s");
        try
        {
            await using var conn = await RabbitTestEnv.ConnectAsync(o);
            await using var ch = await conn.CreateChannelAsync();

            await RabbitTopology.DeclareAsync(ch, o, default);
            await RabbitTopology.DeclareAsync(ch, o, default); // idempotent

            foreach (var delay in o.RetrySchedule)
                Assert.Equal(
                    0u,
                    (await ch.QueueDeclarePassiveAsync(o.RetryQueueName(delay))).MessageCount
                );
            Assert.Equal(0u, (await ch.QueueDeclarePassiveAsync(o.DeadLetterQueue)).MessageCount);
        }
        finally
        {
            await RabbitTestEnv.CleanupAsync(o);
        }
    }

    [IntegrationFact(Env)]
    public async Task Retry_queue_het_TTL_thi_message_tu_quay_ve_queue_lam_viec_giu_nguyen_header()
    {
        var o = RabbitTestEnv.NewOptions("1s");
        try
        {
            await using var conn = await RabbitTestEnv.ConnectAsync(o);
            await using var ch = await conn.CreateChannelAsync();
            await RabbitTopology.DeclareAsync(ch, o, default);

            var id = Guid.NewGuid().ToString();
            var props = new BasicProperties
            {
                Persistent = true,
                MessageId = id,
                Headers = new Dictionary<string, object?> { [RabbitTopology.AttemptHeader] = 1 },
            };
            await ch.BasicPublishAsync(
                o.RetryExchange,
                o.RetryQueueName(TimeSpan.FromSeconds(1)),
                false,
                props,
                Encoding.UTF8.GetBytes("{}")
            );

            // Chưa hết TTL thì chưa có trong queue làm việc.
            Assert.Null(await ch.BasicGetAsync(o.Queue, autoAck: true));

            var got = await RabbitTestEnv.WaitForMessageAsync(ch, o.Queue, TimeSpan.FromSeconds(8));
            Assert.NotNull(got);
            Assert.Equal(id, got!.BasicProperties.MessageId);
            Assert.Equal(
                1,
                Convert.ToInt32(got.BasicProperties.Headers![RabbitTopology.AttemptHeader])
            );
            await ch.BasicAckAsync(got.DeliveryTag, false);
        }
        finally
        {
            await RabbitTestEnv.CleanupAsync(o);
        }
    }
}
