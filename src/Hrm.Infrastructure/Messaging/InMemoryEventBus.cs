using System.Collections.Concurrent;
using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Observability;
using Hrm.Contracts.Common;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Messaging;

/// <summary>
/// Bus giả chỉ dành cho dev/test (không có broker): ghi nhớ và log thông điệp, không giao cho ai.
/// Đường chạy thật dùng <see cref="RabbitMqEventBus"/>; DI chỉ chọn lớp này khi không cấu hình
/// <c>Rabbit:Host</c> hoặc đặt rõ <c>Messaging:Provider=InMemory</c>.
/// </summary>
public sealed class InMemoryEventBus : IEventBus, IMessagePublisher
{
    private const int MaxRemembered = 1000;
    private readonly ILogger<InMemoryEventBus>? _logger;
    private readonly ConcurrentQueue<OutboundMessage> _published = new();

    public InMemoryEventBus(ILogger<InMemoryEventBus>? logger = null) => _logger = logger;

    /// <summary>Các thông điệp đã "gửi", theo thứ tự (cho test).</summary>
    public IReadOnlyCollection<OutboundMessage> Published => _published.ToArray();

    public Task PublishAsync<TEvent>(TEvent @event, CancellationToken ct)
        where TEvent : IntegrationEvent
    {
        var type = @event.GetType();
        return PublishAsync(
            new OutboundMessage(
                @event.EventId,
                MessageRouting.RoutingKeyFor(type),
                type.Name,
                HrmTelemetry.SerializeEvent(@event),
                @event.CorrelationId
            ),
            ct
        );
    }

    public Task PublishAsync(OutboundMessage message, CancellationToken ct)
    {
        _published.Enqueue(message);
        while (_published.Count > MaxRemembered)
            _published.TryDequeue(out _);
        _logger?.LogInformation(
            "[InMemoryEventBus] {Type} routingKey={RoutingKey} messageId={MessageId} correlationId={CorrelationId}",
            message.Type,
            message.RoutingKey,
            message.MessageId,
            message.CorrelationId
        );
        return Task.CompletedTask;
    }
}
