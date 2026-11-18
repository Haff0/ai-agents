using Hrm.Contracts.Common;

namespace Hrm.Contracts.Events;

/// <param name="TenantId">
/// Tenant sở hữu request. Worker dựng ITenantContext từ giá trị này; Guid.Empty (message phát hành trước plan 015)
/// nghĩa là chưa biết và Worker xử lý ở chế độ hệ thống.
/// </param>
/// <param name="ProjectId">Project của request (thông tin để log/quan sát; nguồn sự thật vẫn là bản ghi trong DB).</param>
public sealed record WorkRequestCreatedEvent(
    Guid EventId,
    DateTime OccurredUtc,
    string CorrelationId,
    Guid WorkRequestId,
    string Title,
    Guid TenantId = default,
    Guid ProjectId = default
) : IntegrationEvent(EventId, OccurredUtc, CorrelationId)
{
    /// <summary>Origin do entry point server chọn, null với event cũ. Không nhận từ body HTTP.</summary>
    public string? TriggerSource { get; init; }
}
