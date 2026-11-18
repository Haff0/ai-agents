using Hrm.Contracts.Events;
using Hrm.Infrastructure.Messaging;
using Xunit;

namespace Hrm.Tests.Persistence;

public class RabbitMqEventBusTests
{
    [Fact]
    public void RoutingKey_khop_voi_binding_cua_worker()
    {
        Assert.Equal(
            "workrequest.created",
            RabbitMqEventBus.RoutingKeyFor(typeof(WorkRequestCreatedEvent))
        );
        Assert.Equal(
            "workrequest.cancelrequested",
            RabbitMqEventBus.RoutingKeyFor(typeof(WorkRequestCancelRequestedEvent))
        );
    }
}
