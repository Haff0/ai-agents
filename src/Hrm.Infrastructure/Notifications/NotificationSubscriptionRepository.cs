using Hrm.Application.Abstractions.Notifications;
using Hrm.Domain.Notifications;
using Hrm.Infrastructure.Pagination;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Notifications;

public sealed class NotificationSubscriptionRepository : INotificationSubscriptionRepository
{
    private readonly AppDbContext _db;

    public NotificationSubscriptionRepository(AppDbContext db) => _db = db;

    public async Task AddAsync(NotificationSubscription subscription, CancellationToken ct)
    {
        _db.NotificationSubscriptions.Add(subscription);
        await _db.SaveChangesAsync(ct);
    }

    public Task<NotificationSubscription?> GetAsync(Guid id, CancellationToken ct) =>
        _db.NotificationSubscriptions.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task<IReadOnlyList<NotificationSubscription>> ListAsync(CancellationToken ct) =>
        await _db.NotificationSubscriptions.AsNoTracking().ToListAsync(ct);

    public Task<int> CountByCreatorAsync(string createdBy, CancellationToken ct) =>
        _db.NotificationSubscriptions.CountAsync(x => x.CreatedBy == createdBy, ct);

    public async Task DeleteAsync(NotificationSubscription subscription, CancellationToken ct)
    {
        if (_db.Database.IsRelational())
        {
            await _db
                .NotificationDeliveries.Where(x => x.SubscriptionId == subscription.Id)
                .ExecuteDeleteAsync(ct);
        }
        else
        {
            var rows = await _db
                .NotificationDeliveries.Where(x => x.SubscriptionId == subscription.Id)
                .ToListAsync(ct);
            _db.NotificationDeliveries.RemoveRange(rows);
        }

        _db.NotificationSubscriptions.Remove(subscription);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<NotificationDelivery>> ListDeliveriesCursorAsync(
        Guid subscriptionId,
        NotificationDeliveryStatus? status,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) =>
        await _db
            .NotificationDeliveries.AsNoTracking()
            .Where(d =>
                d.SubscriptionId == subscriptionId && (status == null || d.Status == status)
            )
            .Seek(position)
            .ToArrayAsync(ct);

    public async Task<(IReadOnlyList<NotificationDelivery> Items, int Total)> ListDeliveriesAsync(
        Guid subscriptionId,
        NotificationDeliveryStatus? status,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        var q = _db
            .NotificationDeliveries.AsNoTracking()
            .Where(x => x.SubscriptionId == subscriptionId);
        if (status is not null)
            q = q.Where(x => x.Status == status);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(x => x.CreatedUtc)
            .ThenBy(x => x.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);
        return (items, total);
    }

    public Task<NotificationDelivery?> GetDeliveryAsync(
        Guid subscriptionId,
        Guid deliveryId,
        CancellationToken ct
    ) =>
        _db.NotificationDeliveries.FirstOrDefaultAsync(
            x => x.Id == deliveryId && x.SubscriptionId == subscriptionId,
            ct
        );

    public async Task SaveDeliveryAsync(NotificationDelivery delivery, CancellationToken ct)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Dispatcher vừa nhận/ghi kết quả hàng này: người gọi thử lại nếu muốn.
            _db.ChangeTracker.Clear();
            throw;
        }
    }
}
