using System.Net;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Abstractions.Notifications;

/// <summary>Thiếu <c>Notifications:SecretKey</c> (hoặc khoá sai định dạng): không mã hoá/giải mã được secret.</summary>
public sealed class NotificationsNotConfiguredException : InvalidOperationException
{
    public NotificationsNotConfiguredException(string message)
        : base(message) { }
}

/// <summary>
/// Mã hoá URL đích và secret webhook khi nghỉ (at rest). Secret HMAC phải khôi phục được để ký nên không băm một chiều
/// như API key (plan 004); thay vào đó mã hoá bằng khoá lấy từ biến môi trường.
/// </summary>
public interface INotificationSecretProtector
{
    bool IsConfigured { get; }

    /// <param name="purpose">Gắn vào dữ liệu xác thực (AAD) để không hoán đổi được giá trị giữa các cột.</param>
    /// <exception cref="NotificationsNotConfiguredException">Chưa cấu hình khoá.</exception>
    string Protect(string plaintext, string purpose);

    /// <exception cref="NotificationsNotConfiguredException">Chưa cấu hình khoá.</exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">Dữ liệu hỏng hoặc được mã hoá bằng khoá khác.</exception>
    string Unprotect(string protectedValue, string purpose);
}

public static class NotificationSecretPurposes
{
    public const string Url = "url";
    public const string Secret = "secret";
}

/// <summary>Phân giải tên miền; tách ra để kiểm tra SSRF (DNS rebinding) có thể giả lập trong test.</summary>
public interface IHostResolver
{
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct);
}

/// <summary>
/// Hộp thư đi của thông báo (plan 020). <see cref="EnqueueAsync"/> chỉ thêm các hàng <see cref="NotificationDelivery"/> vào
/// unit of work hiện tại (cùng <c>DbContext</c> với <c>IWorkRepository</c>) nên được lưu CÙNG transaction với lần lưu kế tiếp
/// của repository: đổi trạng thái request và phát thông báo hoặc cùng xảy ra hoặc cùng không.
/// Quy ước dùng giống <c>IEventOutbox</c>: gọi TRƯỚC lời gọi lưu của repository. Lỗi tra cứu subscription không bao giờ
/// được làm hỏng việc đổi trạng thái (implementation nuốt và ghi log).
/// </summary>
public interface INotificationOutbox
{
    Task EnqueueAsync(
        NotificationEventType type,
        WorkRequest request,
        string correlationId,
        CancellationToken ct
    );
}

public interface INotificationSubscriptionRepository
{
    Task<IReadOnlyList<NotificationDelivery>> ListDeliveriesCursorAsync(
        Guid subscriptionId,
        NotificationDeliveryStatus? status,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) => throw new NotSupportedException();
    Task AddAsync(NotificationSubscription subscription, CancellationToken ct);
    Task<NotificationSubscription?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>Mọi subscription của tenant hiện tại (đã lọc theo <c>ITenantContext</c>).</summary>
    Task<IReadOnlyList<NotificationSubscription>> ListAsync(CancellationToken ct);

    Task<int> CountByCreatorAsync(string createdBy, CancellationToken ct);

    /// <summary>Xoá subscription cùng toàn bộ hàng gửi của nó.</summary>
    Task DeleteAsync(NotificationSubscription subscription, CancellationToken ct);

    Task<(IReadOnlyList<NotificationDelivery> Items, int Total)> ListDeliveriesAsync(
        Guid subscriptionId,
        NotificationDeliveryStatus? status,
        int skip,
        int take,
        CancellationToken ct
    );

    Task<NotificationDelivery?> GetDeliveryAsync(
        Guid subscriptionId,
        Guid deliveryId,
        CancellationToken ct
    );

    Task SaveDeliveryAsync(NotificationDelivery delivery, CancellationToken ct);
}
