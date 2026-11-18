using Hrm.Application.Abstractions.Laya;
using Hrm.Domain.Laya;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Laya;

public sealed class EfLayaShadowLogger : ILayaShadowLogger
{
    private readonly AppDbContext _db;

    public EfLayaShadowLogger(AppDbContext db) => _db = db;

    public async Task LogAsync(LayaShadowLog entry, CancellationToken ct)
    {
        _db.LayaShadowLogs.Add(entry);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch
        {
            _db.Entry(entry).State = EntityState.Detached;
            throw;
        }
    }

    public async Task<IReadOnlyList<LayaShadowLog>> ExportAsync(DateTime? sinceUtc, int take, CancellationToken ct)
    {
        var q = _db.LayaShadowLogs.AsNoTracking().AsQueryable();
        if (sinceUtc is { } since)
            q = q.Where(x => x.CreatedUtc >= since);
        return await q.OrderByDescending(x => x.CreatedUtc)
            .Take(Math.Clamp(take, 1, 50000))
            .ToListAsync(ct);
    }
}
