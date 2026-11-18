using Hrm.Contracts.Common;

namespace Hrm.Contracts.Events;

/// <summary>
/// Yêu cầu Worker lập chỉ mục mã nguồn cho một job đã được ghi trong DB (plan 010). Thông điệp chỉ mang định danh;
/// repo/nhánh/chế độ đọc từ bản ghi job (nguồn sự thật), nên thông điệp giao lại hay giả mạo không đổi được việc phải làm.
/// </summary>
/// <param name="TenantId">Tenant sở hữu job: Worker dựng ITenantContext từ giá trị này trước mọi truy vấn.</param>
public sealed record IndexJobRequestedEvent(
    Guid EventId,
    DateTime OccurredUtc,
    string CorrelationId,
    Guid JobId,
    Guid TenantId = default,
    Guid ProjectId = default
) : IntegrationEvent(EventId, OccurredUtc, CorrelationId);
