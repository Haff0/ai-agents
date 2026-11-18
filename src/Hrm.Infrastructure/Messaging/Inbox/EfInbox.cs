using Hrm.Application.Abstractions.Messaging;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Messaging.Inbox;

/// <summary>Inbox lưu trong bảng ProcessedMessages (khoá chính MessageId + Consumer chống ghi trùng).</summary>
public sealed class EfInbox : IInbox
{
    private readonly AppDbContext _db;
    private readonly TimeProvider _time;

    public EfInbox(AppDbContext db, TimeProvider? time = null)
    {
        _db = db;
        _time = time ?? TimeProvider.System;
    }

    public Task<bool> HasProcessedAsync(Guid messageId, string consumer, CancellationToken ct) =>
        _db.Set<ProcessedMessage>()
            .AsNoTracking()
            .AnyAsync(x => x.MessageId == messageId && x.Consumer == consumer, ct);

    public async Task<bool> TryMarkProcessedAsync(
        Guid messageId,
        string consumer,
        CancellationToken ct
    )
    {
        if (await HasProcessedAsync(messageId, consumer, ct))
            return false;

        var row = new ProcessedMessage
        {
            MessageId = messageId,
            Consumer = consumer,
            ProcessedUtc = _time.GetUtcNow().UtcDateTime,
        };
        _db.Set<ProcessedMessage>().Add(row);
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // Một consumer khác vừa ghi cùng khoá: coi là đã xử lý.
            _db.Entry(row).State = EntityState.Detached;
            return false;
        }
    }

    /// <summary>Dọn bản ghi Inbox quá hạn lưu giữ.</summary>
    public async Task<int> PurgeAsync(TimeSpan retention, CancellationToken ct)
    {
        var cutoff = _time.GetUtcNow().UtcDateTime - retention;
        var set = _db.Set<ProcessedMessage>();
        if (_db.Database.IsRelational())
            return await set.Where(x => x.ProcessedUtc < cutoff).ExecuteDeleteAsync(ct);

        var old = await set.Where(x => x.ProcessedUtc < cutoff).ToListAsync(ct);
        set.RemoveRange(old);
        await _db.SaveChangesAsync(ct);
        return old.Count;
    }
}
