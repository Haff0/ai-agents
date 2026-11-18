using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Routing;
using Hrm.Domain.Notifications;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Plans;

/// <summary>
/// Gửi thông báo (plan 020) cho sự kiện của PlanRun qua WorkRequest neo của nó. Mã tương quan xác định theo (run, loại) nên
/// cùng một sự kiện không bao giờ tạo hai lần giao.
/// </summary>
public static class PlanRunNotifier
{
    public static async Task NotifyAsync(
        AppDbContext db,
        INotificationOutbox? outbox,
        PlanRun run,
        NotificationEventType type,
        string kind,
        CancellationToken ct
    )
    {
        if (outbox is null)
            return;
        await DispatchCostRunner
            .EnsureAnchorAsync(
                db,
                new DispatchCostContext(
                    run.AnchorWorkRequestId,
                    run.PlanId,
                    "plan-run",
                    ModelTier.T0,
                    run.ProjectId
                ),
                run.TenantId,
                run.ProjectId,
                ct
            )
            .ConfigureAwait(false);
        var anchor = await db
            .WorkRequests.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == run.AnchorWorkRequestId, ct)
            .ConfigureAwait(false);
        if (anchor is null)
            return;
        await outbox
            .EnqueueAsync(type, anchor, $"planrun-{run.Id:N}-{kind}", ct)
            .ConfigureAwait(false);
    }
}
