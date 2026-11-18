namespace Hrm.Domain.Notifications;

/// <summary>Kênh nhận thông báo: webhook HTTP chung (có chữ ký HMAC) hoặc incoming webhook của Slack/Teams.</summary>
public enum NotificationChannelKind
{
    Webhook = 0,
    Slack = 1,
    Teams = 2,
}

/// <summary>
/// Loại sự kiện có thể đăng ký. <see cref="ApprovalRequired"/> (plan 021) và <see cref="BudgetExceeded"/> (plan 007)
/// được nhận đăng ký sớm nhưng chỉ được phát khi hai plan đó có mặt.
/// </summary>
public enum NotificationEventType
{
    WorkRequestCompleted = 0,
    WorkRequestFailed = 1,
    WorkRequestCancelled = 2,
    ApprovalRequired = 3,
    BudgetExceeded = 4,
    BudgetThresholdCrossed = 5,
}

public enum NotificationDeliveryStatus
{
    /// <summary>Chờ gửi (lần đầu hoặc đang chờ thử lại tới <c>NextAttemptUtc</c>).</summary>
    Pending = 0,
    Delivered = 1,

    /// <summary>Hết số lần thử hoặc lỗi vĩnh viễn; giữ lại để xem và gửi lại thủ công.</summary>
    DeadLetter = 2,

    /// <summary>Subscription không còn dùng được nên bỏ, không gửi nữa.</summary>
    Cancelled = 3,
}
