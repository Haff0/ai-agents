using Hrm.Domain.Chat;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Infrastructure.Chat;

public sealed class ChatStore(AppDbContext db, TimeProvider time)
{
    private ChatTenantLease? _lease;

    public async Task<bool> ClaimAsync(Guid tenantId, string owner, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var row = await db.Set<ChatTenantLease>()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId, ct);
        if (row is not null && row.Owner is not null && row.UntilUtc > now)
            return false;
        if (row is null)
        {
            row = new ChatTenantLease { TenantId = tenantId };
            db.Add(row);
        }
        row.Owner = owner;
        row.UntilUtc = now.AddMinutes(10);
        row.Version++;
        try
        {
            await db.SaveChangesAsync(ct);
            _lease = row;
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public void Fence(ChatBinding binding)
    {
        var lease = _lease ?? throw new InvalidOperationException("chat.lease_required");
        if (lease.UntilUtc <= time.GetUtcNow().UtcDateTime)
            throw new InvalidOperationException("chat.lease_expired");
        if (db.Entry(lease).State == EntityState.Detached)
            db.Attach(lease);
        lease.Version++;
        binding.Version++;
        // Version updates in the same SaveChanges fence every durable transition and quota reservation.
    }

    public async Task SaveAsync(ChatBinding binding, CancellationToken ct)
    {
        Fence(binding);
        await db.SaveChangesAsync(ct);
    }

    public async Task ReleaseAsync(CancellationToken ct)
    {
        if (_lease is null)
            return;
        var row = await db.Set<ChatTenantLease>()
            .SingleOrDefaultAsync(x => x.TenantId == _lease.TenantId, ct);
        if (row is null || row.Owner != _lease.Owner)
        {
            _lease = null;
            return;
        }
        row.Owner = null;
        row.UntilUtc = time.GetUtcNow().UtcDateTime;
        row.Version++;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
        }
        _lease = null;
    }

    public async Task<bool> FreshAsync(ChatBinding binding, CancellationToken ct)
    {
        if (_lease is null)
            return false;
        var owner = _lease.Owner;
        var version = _lease.Version;
        var valid = await db.Set<ChatTenantLease>()
            .AsNoTracking()
            .AnyAsync(
                x =>
                    x.TenantId == binding.TenantId
                    && x.Owner == owner
                    && x.Version == version
                    && x.UntilUtc > time.GetUtcNow().UtcDateTime,
                ct
            );
        if (!valid)
            return false;
        await db.Entry(binding).ReloadAsync(ct);
        return !binding.Disconnected;
    }
}
