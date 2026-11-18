using Hrm.Contracts.Common;

namespace Hrm.Application.Abstractions.Messaging;

/// <summary>
/// Hộp thư đi (Outbox pattern). <see cref="Enqueue{TEvent}"/> chỉ đưa sự kiện vào unit of work hiện tại
/// (cùng <c>DbContext</c> với <see cref="IWorkRepository"/>); sự kiện được ghi xuống DB <b>cùng một transaction</b>
/// với lần lưu kế tiếp của repository (AddAsync/UpdateAsync). Nhờ đó "đổi trạng thái WorkRequest" và "phát sự kiện"
/// hoặc cùng thành công hoặc cùng không xảy ra. <c>OutboxDispatcher</c> sẽ gửi sự kiện lên broker sau đó.
///
/// Quy ước dùng: gọi <c>Enqueue</c> TRƯỚC lời gọi lưu của repository.
/// </summary>
public interface IEventOutbox
{
    void Enqueue<TEvent>(TEvent @event)
        where TEvent : IntegrationEvent;
}
