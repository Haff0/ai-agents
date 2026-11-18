using Hrm.Contracts.Common;

namespace Hrm.Contracts.Events;

/// <param name="TenantId">Tenant sở hữu request (Guid.Empty với message cũ: Worker xử lý ở chế độ hệ thống).</param>
public sealed record WorkRequestCancelRequestedEvent(
    Guid EventId,
    DateTime OccurredUtc,
    string CorrelationId,
    Guid WorkRequestId,
    Guid TenantId = default
) : IntegrationEvent(EventId, OccurredUtc, CorrelationId);
