using Hrm.Application.Abstractions.Routing;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Routing;

public sealed class EfRoutingDecisionLog : IRoutingDecisionLog
{
    private readonly AppDbContext _db;

    public EfRoutingDecisionLog(AppDbContext db) => _db = db;

    public async Task AddAsync(RoutingDecisionLog entry, CancellationToken ct)
    {
        _db.RoutingDecisionLogs.Add(entry);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch
        {
            // Lỗi ghi log (vd. bảng chưa migrate) không được làm hỏng DbContext dùng chung với AgentRun/WorkRequest.
            _db.Entry(entry).State = EntityState.Detached;
            throw;
        }
    }

    public async Task UpdateAsync(RoutingDecisionLog entry, CancellationToken ct)
    {
        if (_db.Entry(entry).State == EntityState.Detached)
            _db.RoutingDecisionLogs.Update(entry);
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

    public async Task<IReadOnlyList<RoutingDecisionLog>> ListAsync(
        DateTime? sinceUtc,
        int take,
        CancellationToken ct
    )
    {
        var q = _db.RoutingDecisionLogs.AsNoTracking().AsQueryable();
        if (sinceUtc is { } since)
            q = q.Where(x => x.CreatedUtc >= since);
        return await q.OrderByDescending(x => x.CreatedUtc)
            .Take(Math.Clamp(take, 1, 20000))
            .ToListAsync(ct);
    }
}
