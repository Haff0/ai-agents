using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Observability;
using Hrm.Contracts.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Hrm.Infrastructure.Messaging;

/// <summary>
/// Publisher RabbitMQ thật: exchange/queue bền, message persistent, publisher confirms, <c>mandatory</c>
/// (không định tuyến được cũng báo lỗi). Mọi thất bại là <see cref="EventPublishException"/>; không có lỗi nào bị nuốt.
/// </summary>
public sealed class RabbitMqEventBus : IEventBus, IMessagePublisher, IAsyncDisposable
{
    private readonly RabbitOptions _options;
    private readonly RabbitPublishChannel _channel;

    public RabbitMqEventBus(IConfiguration config, ILogger<RabbitMqEventBus>? logger = null)
        : this(RabbitOptions.From(config), logger) { }

    private RabbitMqEventBus(RabbitOptions options, ILogger<RabbitMqEventBus>? logger)
    {
        _options = options;
        _channel = new RabbitPublishChannel(
            options,
            "hrm-publisher",
            declareTopology: true,
            logger
        );
    }

    public static RabbitMqEventBus Create(
        RabbitOptions options,
        ILogger<RabbitMqEventBus>? logger = null
    ) => new(options, logger);

    public static string RoutingKeyFor(Type eventType) => MessageRouting.RoutingKeyFor(eventType);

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

    public async Task PublishAsync(OutboundMessage message, CancellationToken ct)
    {
        ActivityContext parent = default;
        try
        {
            using var payload = JsonDocument.Parse(message.Payload);
            if (
                payload.RootElement.ValueKind == JsonValueKind.Object
                && payload.RootElement.TryGetProperty("TraceParent", out var trace)
                && trace.ValueKind == JsonValueKind.String
            )
                ActivityContext.TryParse(trace.GetString(), null, isRemote: true, out parent);
        }
        catch (JsonException) { }
        using var activity = HrmTelemetry.Activities.StartActivity(
            "hrm.rabbitmq.publish",
            ActivityKind.Producer,
            parent
        );
        var props = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            MessageId = message.MessageId.ToString(),
            CorrelationId = message.CorrelationId,
            Type = message.Type,
            Headers = activity is null
                ? null
                : new Dictionary<string, object?> { ["traceparent"] = activity.Id },
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
        };
        await _channel.PublishAsync(
            _options.Exchange,
            message.RoutingKey,
            props,
            Encoding.UTF8.GetBytes(message.Payload),
            mandatory: true,
            ct
        );
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
