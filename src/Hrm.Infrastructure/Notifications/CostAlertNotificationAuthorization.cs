using System.Text.Json;
using Hrm.Contracts.Events;
using Hrm.Domain.Cost;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Notifications;

/// <summary>Kiểm lại người nhận cost ngay trước mỗi send, không lấy quyền System của dispatcher.</summary>
public sealed class CostAlertNotificationAuthorization(AppDbContext db)
{
    public static bool HasExplicitOptIn(NotificationSubscription subscription) =>
        subscription
            .EventTypes.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
            .Contains(nameof(NotificationEventType.BudgetThresholdCrossed), StringComparer.Ordinal);

    public async Task<bool> CanDeliverAsync(
        NotificationDelivery delivery,
        NotificationSubscription subscription,
        CancellationToken ct
    )
    {
        var evt = ReadEvent(delivery.Payload);
        if (!IsCostDelivery(delivery, evt))
            return true;
        if (evt is null || !MatchesDelivery(evt, delivery, subscription))
            return false;
        var current = await ReadCurrentSubscriptionAsync(delivery, subscription, ct);
        if (current is null || !MatchesSubscription(current, subscription))
            return false;
        var saved = await ReadAlertAsync(delivery, evt, ct);
        if (saved is null || !MatchesAlert(saved, evt, delivery))
            return false;
        return await IsCurrentOwnerAsync(evt, current.CreatedBy, ct);
    }

    private static NotificationEvent? ReadEvent(string payload)
    {
        try
        {
            return NotificationEvent.FromJson(payload);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Malformed legacy payload giữ sender handling cũ; cost ref không thể giả legacy để bypass.
    private static bool IsCostDelivery(NotificationDelivery delivery, NotificationEvent? evt) =>
        delivery.EventType == nameof(NotificationEventType.BudgetThresholdCrossed)
        || evt?.Type == nameof(NotificationEventType.BudgetThresholdCrossed)
        || evt?.CostAlert is not null;

    private static bool MatchesDelivery(
        NotificationEvent evt,
        NotificationDelivery delivery,
        NotificationSubscription subscription
    ) =>
        evt.HasValidShape()
        && evt.SchemaVersion == NotificationEvent.CurrentSchemaVersion
        && evt.Type == delivery.EventType
        && evt.EventId == delivery.EventId
        && evt.TenantId == delivery.TenantId
        && delivery.WorkRequestId is null
        && subscription.Id == delivery.SubscriptionId
        && subscription.TenantId == delivery.TenantId
        && HasExplicitOptIn(subscription)
        && (subscription.ProjectId is null || subscription.ProjectId == evt.ProjectId);

    private Task<NotificationSubscription?> ReadCurrentSubscriptionAsync(
        NotificationDelivery delivery,
        NotificationSubscription subscription,
        CancellationToken ct
    ) =>
        db
            .NotificationSubscriptions.AsNoTracking()
            .FirstOrDefaultAsync(
                s => s.Id == subscription.Id && s.TenantId == delivery.TenantId,
                ct
            );

    private static bool MatchesSubscription(
        NotificationSubscription current,
        NotificationSubscription snapshot
    ) =>
        current.ProjectId == snapshot.ProjectId
        && current.CreatedBy == snapshot.CreatedBy
        && current.Kind == snapshot.Kind
        && current.EventTypes == snapshot.EventTypes
        && current.UrlProtected == snapshot.UrlProtected
        && current.SecretProtected == snapshot.SecretProtected;

    private Task<CostAlert?> ReadAlertAsync(
        NotificationDelivery delivery,
        NotificationEvent evt,
        CancellationToken ct
    ) =>
        db
            .CostAlerts.AsNoTracking()
            .FirstOrDefaultAsync(
                a =>
                    a.Id == evt.CostAlert!.Id
                    && a.TenantId == delivery.TenantId
                    && a.ProjectId == evt.ProjectId,
                ct
            );

    private static bool MatchesAlert(
        CostAlert saved,
        NotificationEvent evt,
        NotificationDelivery delivery
    )
    {
        var cost = evt.CostAlert!;
        return saved.Id == delivery.EventId
            && saved.BudgetId == cost.BudgetId
            && saved.Scope.ToString() == cost.Scope
            && saved.ThresholdPercent == cost.ThresholdPercent
            && saved.LimitUsd == cost.LimitUsd
            && saved.SpentUsd == cost.SpentUsd
            && saved.ActiveReservedUsd == cost.ActiveReservedUsd
            && saved.PeriodStartUtc == cost.PeriodStartUtc
            && saved.PeriodEndUtc == cost.PeriodEndUtc
            && saved.CreatedUtc == evt.OccurredUtc;
    }

    private async Task<bool> IsCurrentOwnerAsync(
        NotificationEvent evt,
        string subject,
        CancellationToken ct
    )
    {
        if (
            !await db
                .Projects.AsNoTracking()
                .AnyAsync(p => p.Id == evt.ProjectId && p.TenantId == evt.TenantId, ct)
        )
            return false;
        return await db
            .ProjectMembers.AsNoTracking()
            .AnyAsync(
                m =>
                    m.TenantId == evt.TenantId
                    && m.ProjectId == evt.ProjectId
                    && m.SubjectId == subject
                    && m.Role == ProjectRole.Owner,
                ct
            );
    }
}
