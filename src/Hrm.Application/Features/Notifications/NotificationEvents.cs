using Hrm.Application.Abstractions.Notifications;
using Hrm.Contracts.Events;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Notifications;

/// <summary>Dựng payload sự kiện gửi ra ngoài. Cố ý chỉ lấy id/trạng thái/tiêu đề/liên kết (không mô tả, diff, log, kết quả).</summary>
public static class NotificationEventBuilder
{
    public static NotificationEvent Build(
        NotificationEventType type,
        WorkRequest request,
        string correlationId,
        NotificationOptions options,
        DateTime nowUtc,
        Guid? eventId = null
    )
    {
        var link = $"/api/work-requests/{request.Id:D}";
        if (!string.IsNullOrWhiteSpace(options.PublicBaseUrl))
            link = options.PublicBaseUrl.Trim().TrimEnd('/') + link;

        return new NotificationEvent(
            NotificationEvent.CurrentSchemaVersion,
            eventId ?? Guid.NewGuid(),
            type.ToString(),
            nowUtc,
            correlationId,
            request.TenantId,
            request.ProjectId,
            new NotificationWorkRequestRef(
                request.Id,
                Truncate(request.Title, options.MaxTitleLength),
                request.Status.ToString(),
                link
            )
        );
    }

    /// <summary>Loại sự kiện ứng với trạng thái cuối của request; null nếu chưa phải trạng thái cuối.</summary>
    public static NotificationEventType? TypeForTerminal(WorkRequestStatus status) =>
        status switch
        {
            WorkRequestStatus.Completed => NotificationEventType.WorkRequestCompleted,
            WorkRequestStatus.Failed => NotificationEventType.WorkRequestFailed,
            WorkRequestStatus.Cancelled => NotificationEventType.WorkRequestCancelled,
            _ => null,
        };

    private static string Truncate(string text, int max)
    {
        max = Math.Max(10, max);
        return text.Length <= max ? text : text[..(max - 3)] + "...";
    }
}

public static class NotificationOutboxExtensions
{
    /// <summary>
    /// Phát thông báo cho trạng thái cuối của <paramref name="request"/> (Completed/Failed/Cancelled). Không làm gì khi
    /// chưa có outbox (test dựng tay) hoặc request chưa ở trạng thái cuối. Gọi sau khi đổi trạng thái, TRƯỚC lời gọi lưu.
    /// </summary>
    public static Task NotifyTerminalAsync(
        this INotificationOutbox? outbox,
        WorkRequest request,
        string? correlationId,
        CancellationToken ct
    )
    {
        if (outbox is null)
            return Task.CompletedTask;
        if (NotificationEventBuilder.TypeForTerminal(request.Status) is not { } type)
            return Task.CompletedTask;
        return outbox.EnqueueAsync(type, request, correlationId ?? request.Id.ToString("D"), ct);
    }
}
