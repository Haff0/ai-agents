using System.Text.Json;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Observability;
using Hrm.Contracts.Common;
using Hrm.Infrastructure.Persistence;

namespace Hrm.Infrastructure.Messaging.Outbox;

/// <summary>
/// Ghi sự kiện vào bảng OutboxMessages qua chính <see cref="AppDbContext"/> mà repository đang dùng
/// (scoped), nên được lưu cùng transaction với thay đổi WorkRequest ở lần SaveChanges kế tiếp.
/// </summary>
public sealed class EfEventOutbox : IEventOutbox
{
    private readonly AppDbContext _db;
    private readonly TimeProvider _time;

    public EfEventOutbox(AppDbContext db, TimeProvider? time = null)
    {
        _db = db;
        _time = time ?? TimeProvider.System;
    }

    public void Enqueue<TEvent>(TEvent @event)
        where TEvent : IntegrationEvent
    {
        var type = @event.GetType();
        var now = _time.GetUtcNow().UtcDateTime;
        _db.Set<OutboxMessage>()
            .Add(
                new OutboxMessage
                {
                    Id = @event.EventId,
                    Type = type.Name,
                    RoutingKey = MessageRouting.RoutingKeyFor(type),
                    Payload = HrmTelemetry.SerializeEvent(@event),
                    CorrelationId = @event.CorrelationId,
                    CreatedUtc = now,
                    NextAttemptUtc = now,
                }
            );
    }
}
