using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Contracts.Events;
using Hrm.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Messaging;

public class MessagingProviderTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value))
            .Build();

    [Fact]
    public void Khong_co_Rabbit_Host_thi_dung_InMemory_cho_dev_test() =>
        Assert.Equal(
            MessagingProvider.InMemory,
            MessagingServiceCollectionExtensions.ResolveProvider(Config())
        );

    [Fact]
    public void Co_Rabbit_Host_thi_dung_RabbitMq_that() =>
        Assert.Equal(
            MessagingProvider.RabbitMq,
            MessagingServiceCollectionExtensions.ResolveProvider(Config(("Rabbit:Host", "mq")))
        );

    [Fact]
    public void Provider_khai_bao_ro_thang_Rabbit_Host()
    {
        Assert.Equal(
            MessagingProvider.InMemory,
            MessagingServiceCollectionExtensions.ResolveProvider(
                Config(("Rabbit:Host", "mq"), ("Messaging:Provider", "inmemory"))
            )
        );
        Assert.Equal(
            MessagingProvider.RabbitMq,
            MessagingServiceCollectionExtensions.ResolveProvider(
                Config(("Messaging:Provider", "RabbitMq"))
            )
        );
    }

    [Fact]
    public void Provider_sai_gia_tri_bao_loi_ro_rang() =>
        Assert.Throws<InvalidOperationException>(() =>
            MessagingServiceCollectionExtensions.ResolveProvider(
                Config(("Messaging:Provider", "kafka"))
            )
        );

    [Fact]
    public async Task DI_chon_RabbitMqEventBus_cho_ca_IEventBus_va_IMessagePublisher()
    {
        var config = Config(("Rabbit:Host", "mq"));
        await using var sp = new ServiceCollection()
            .AddSingleton(config)
            .AddMessaging(config)
            .BuildServiceProvider();

        var bus = sp.GetRequiredService<IEventBus>();
        Assert.IsType<RabbitMqEventBus>(bus);
        Assert.Same(bus, sp.GetRequiredService<IMessagePublisher>());
    }

    [Fact]
    public async Task InMemory_ghi_nho_thong_diep_voi_routing_key_va_message_id()
    {
        using var sp = new ServiceCollection().AddMessaging(Config()).BuildServiceProvider();
        var bus = Assert.IsType<InMemoryEventBus>(sp.GetRequiredService<IEventBus>());
        var evt = new WorkRequestCreatedEvent(
            Guid.NewGuid(),
            DateTime.UtcNow,
            "c1",
            Guid.NewGuid(),
            "t"
        );

        await bus.PublishAsync(evt, default);

        var msg = Assert.Single(bus.Published);
        Assert.Equal(evt.EventId, msg.MessageId);
        Assert.Equal("workrequest.created", msg.RoutingKey);
        Assert.Equal(nameof(WorkRequestCreatedEvent), msg.Type);
        Assert.Contains(evt.WorkRequestId.ToString(), msg.Payload);
    }
}
