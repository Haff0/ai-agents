using System.Diagnostics;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Contracts.Events;
using Hrm.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;

namespace Hrm.Tests.Messaging;

/// <summary>Không cần broker: broker "tắt" = cổng đóng, publish phải báo lỗi rõ ràng và không treo.</summary>
public class RabbitPublisherFailureTests
{
    private static RabbitMqEventBus DeadBroker() =>
        new(
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Rabbit:Host"] = "127.0.0.1",
                        ["Rabbit:Port"] = "1",
                        ["Rabbit:PublishConfirmTimeoutSeconds"] = "3",
                    }
                )
                .Build()
        );

    [Fact]
    public async Task Broker_tat_thi_publish_bao_loi_EventPublishException_khong_im_lang()
    {
        await using var bus = DeadBroker();
        var evt = new WorkRequestCreatedEvent(
            Guid.NewGuid(),
            DateTime.UtcNow,
            "c",
            Guid.NewGuid(),
            "t"
        );

        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<EventPublishException>(() =>
            bus.PublishAsync(evt, default)
        );

        Assert.True(ex.IsInfrastructureFailure, $"Kind={ex.Kind}");
        Assert.Contains("127.0.0.1:1", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"Publish treo {sw.Elapsed}");
    }

    [Fact]
    public async Task Publish_nhieu_lan_khi_broker_tat_van_bao_loi_moi_lan()
    {
        await using var bus = DeadBroker();
        for (var i = 0; i < 2; i++)
        {
            var msg = new OutboundMessage(Guid.NewGuid(), "workrequest.created", "X", "{}", null);
            await Assert.ThrowsAsync<EventPublishException>(() => bus.PublishAsync(msg, default));
        }
    }

    [Fact]
    public async Task Huy_boi_nguoi_goi_khong_bi_boc_thanh_loi_publish()
    {
        await using var bus = DeadBroker();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var msg = new OutboundMessage(Guid.NewGuid(), "workrequest.created", "X", "{}", null);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            bus.PublishAsync(msg, cts.Token)
        );
    }
}
