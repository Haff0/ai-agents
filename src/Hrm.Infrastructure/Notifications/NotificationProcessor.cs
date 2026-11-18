using Hrm.Application.Abstractions.Notifications;
using Hrm.Domain.Notifications;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Notifications;

/// <param name="DeliveryId">Hàng đã xử lý.</param>
/// <param name="Status">Trạng thái sau lần xử lý: Pending (chờ thử lại), Delivered, DeadLetter hoặc Cancelled.</param>
public sealed record NotificationProcessResult(
    Guid DeliveryId,
    NotificationDeliveryStatus Status,
    int Attempts
);

/// <summary>
/// Gửi MỘT hàng thông báo đang tới hạn: nhận hàng bằng cập nhật có điều kiện (token đồng thời, nhiều dispatcher/instance
/// không bao giờ lấy trùng), gửi NGOÀI transaction DB (một receiver chậm không giữ khoá), rồi ghi kết quả.
/// Chết giữa chừng thì claim hết hạn và hàng được gửi lại: at-least-once, <c>EventId</c> ổn định để bên nhận khử trùng.
/// Chạy trong ngữ cảnh hệ thống (xuyên mọi tenant).
/// </summary>
public sealed class NotificationProcessor
{
    // Số ứng viên xem xét mỗi lần nhận: đủ để lướt qua vài hàng bị dispatcher khác giành trước.
    private const int CandidateWindow = 10;

    private readonly AppDbContext _db;
    private readonly INotificationSender _sender;
    private readonly NotificationOptions _options;
    private readonly TimeProvider _time;
    private readonly Func<double> _jitter;
    private readonly ILogger<NotificationProcessor>? _logger;
    private readonly CostAlertNotificationAuthorization _costAuthorization;

    public NotificationProcessor(
        AppDbContext db,
        INotificationSender sender,
        NotificationOptions options,
        TimeProvider? time = null,
        ILogger<NotificationProcessor>? logger = null,
        Func<double>? jitter = null,
        CostAlertNotificationAuthorization? costAuthorization = null
    )
    {
        _db = db;
        _sender = sender;
        _options = options;
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _jitter = jitter ?? Random.Shared.NextDouble;
        _costAuthorization = costAuthorization ?? new CostAlertNotificationAuthorization(db);
    }

    /// <returns>null nếu không còn hàng nào tới hạn.</returns>
    public async Task<NotificationProcessResult?> ProcessNextAsync(CancellationToken ct)
    {
        var claimed = await ClaimAsync(ct);
        if (claimed is null)
            return null;

        var delivery = claimed.Value.Delivery;
        var subscription = claimed.Value.Subscription;

        SendResult result;
        try
        {
            if (!await AuthorizeCostDeliveryAsync(delivery, subscription, ct))
                return new NotificationProcessResult(
                    delivery.Id,
                    delivery.Status,
                    delivery.Attempts
                );
            result = await _sender.SendAsync(delivery, subscription, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Đang tắt, chưa biết kết quả: nhả claim và không tính lần thử.
            await TrySaveAsync(() => delivery.ReleaseClaim(), delivery);
            throw;
        }
        catch (Exception ex)
        {
            // Sender không được ném; nếu có thì coi là lỗi tạm thời để không mất sự kiện.
            _logger?.LogError(ex, "Sender ném ngoại lệ khi gửi delivery {Id}.", delivery.Id);
            result = SendResult.Retry($"Unexpected sender error: {ex.GetType().Name}");
        }

        await TrySaveAsync(() => Record(delivery, result), delivery);
        return new NotificationProcessResult(delivery.Id, delivery.Status, delivery.Attempts);
    }

    private async Task<bool> AuthorizeCostDeliveryAsync(
        NotificationDelivery delivery,
        NotificationSubscription subscription,
        CancellationToken ct
    )
    {
        if (await _costAuthorization.CanDeliverAsync(delivery, subscription, ct))
            return true;
        await TrySaveAsync(
            () =>
                delivery.MarkCancelled(
                    _time.GetUtcNow().UtcDateTime,
                    "Cost notification no longer authorized or does not match its saved event."
                ),
            delivery
        );
        return false;
    }

    private void Record(NotificationDelivery delivery, SendResult result)
    {
        var now = _time.GetUtcNow().UtcDateTime;

        switch (result.Outcome)
        {
            case SendOutcome.Delivered:
                delivery.MarkDelivered(now, result.StatusCode);
                break;

            case SendOutcome.Permanent:
                delivery.MarkDeadLetter(
                    now,
                    result.Error ?? "Permanent failure.",
                    result.StatusCode
                );
                _logger?.LogWarning(
                    "Thông báo {Id} vào dead-letter (lỗi vĩnh viễn): {Error}",
                    delivery.Id,
                    result.Error
                );
                break;

            default:
                RecordTransient(delivery, result, now);
                break;
        }
    }

    /// <summary>Lỗi tạm thời: hết số lần thử thì dead-letter, nếu không thì hẹn lại theo backoff (tôn trọng Retry-After nếu lớn hơn).</summary>
    private void RecordTransient(NotificationDelivery delivery, SendResult result, DateTime now)
    {
        if (delivery.Attempts >= _options.EffectiveMaxAttempts)
        {
            delivery.MarkDeadLetter(
                now,
                $"Gave up after {delivery.Attempts} attempts: {result.Error}",
                result.StatusCode
            );
            _logger?.LogWarning(
                "Thông báo {Id} vào dead-letter sau {Attempts} lần thử.",
                delivery.Id,
                delivery.Attempts
            );
            return;
        }
        var wait = _options.BackoffFor(delivery.Attempts, _jitter());
        if (result.RetryAfter is { } hinted && hinted > wait)
            wait = hinted;
        delivery.MarkRetry(now + wait, result.Error ?? "Transient failure.", result.StatusCode);
    }

    private async Task<(
        NotificationDelivery Delivery,
        NotificationSubscription Subscription
    )?> ClaimAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var candidates = await _db
            .NotificationDeliveries.Where(d =>
                d.Status == NotificationDeliveryStatus.Pending
                && d.NextAttemptUtc <= now
                && (d.ClaimedUntilUtc == null || d.ClaimedUntilUtc < now)
            )
            .OrderBy(d => d.NextAttemptUtc)
            .ThenBy(d => d.Id)
            .Take(CandidateWindow)
            .ToListAsync(ct);

        foreach (var delivery in candidates)
        {
            var subscription = await _db
                .NotificationSubscriptions.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == delivery.SubscriptionId, ct);

            try
            {
                if (subscription is null)
                {
                    delivery.MarkCancelled(now, "Subscription no longer exists.");
                    await _db.SaveChangesAsync(CancellationToken.None);
                    continue;
                }

                if (delivery.Attempts >= _options.EffectiveMaxAttempts)
                {
                    // Đã bị nhận đủ số lần mà không ghi được kết quả (dispatcher chết liên tục khi gửi hàng này):
                    // dừng lại thay vì xoay vòng vô hạn.
                    delivery.MarkDeadLetter(
                        now,
                        $"Gave up: {delivery.Attempts} attempts were started but no result was recorded.",
                        null
                    );
                    await _db.SaveChangesAsync(CancellationToken.None);
                    continue;
                }

                delivery.Claim(now, _options.ClaimDuration);
                await _db.SaveChangesAsync(CancellationToken.None);
                return (delivery, subscription);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Dispatcher khác nhận trước (hoặc subscription vừa bị xoá): bỏ qua hàng này.
                _db.Entry(delivery).State = EntityState.Detached;
            }
        }

        return null;
    }

    private async Task TrySaveAsync(Action mutate, NotificationDelivery delivery)
    {
        try
        {
            mutate();
            await _db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Claim đã hết hạn và hàng được nhận lại (hoặc subscription bị xoá giữa chừng): bên giữ claim mới quyết định.
            _db.Entry(delivery).State = EntityState.Detached;
            _logger?.LogWarning(
                "Mất claim của thông báo {Id} trước khi ghi kết quả; bên giữ claim mới sẽ xử lý.",
                delivery.Id
            );
        }
    }
}
