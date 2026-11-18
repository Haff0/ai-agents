using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Pagination;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Repositories;

public sealed class WorkRequestQueries : IWorkRequestQueries
{
    private readonly AppDbContext _db;

    public WorkRequestQueries(AppDbContext db) => _db = db;

    public async Task<(IReadOnlyList<WorkRequest> Items, int Total)> ListAsync(
        IReadOnlyCollection<Guid>? projectIds,
        WorkRequestStatus? status,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        var q = _db.WorkRequests.AsNoTracking().AsQueryable();
        if (projectIds is not null)
        {
            var ids = projectIds.ToArray();
            q = q.Where(x => ids.Contains(x.ProjectId));
        }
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

    public async Task<IReadOnlyList<WorkRequest>> ListCursorAsync(
        IReadOnlyCollection<Guid> projects,
        WorkRequestStatus? status,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    )
    {
        var ids = projects.ToArray();
        return await _db
            .WorkRequests.AsNoTracking()
            .Where(w => ids.Contains(w.ProjectId) && (status == null || w.Status == status))
            .Seek(position)
            .ToArrayAsync(ct);
    }

    public Task<Guid?> GetProjectIdAsync(Guid workRequestId, CancellationToken ct) =>
        _db
            .WorkRequests.AsNoTracking()
            .Where(x => x.Id == workRequestId)
            .Select(x => (Guid?)x.ProjectId)
            .FirstOrDefaultAsync(ct);

    public Task<int> CountRunningAsync(
        Guid? projectId,
        DateTime notOlderThanUtc,
        CancellationToken ct
    ) =>
        _db.WorkRequests.CountAsync(
            x =>
                (x.Status == WorkRequestStatus.Running || x.Status == WorkRequestStatus.Cancelling)
                && x.UpdatedUtc >= notOlderThanUtc
                && (projectId == null || x.ProjectId == projectId),
            ct
        );

    public Task<int> CountQueuedAsync(Guid? projectId, CancellationToken ct) =>
        _db.WorkRequests.CountAsync(
            x =>
                x.Status == WorkRequestStatus.Queued
                && (projectId == null || x.ProjectId == projectId),
            ct
        );

    public Task<int> CountCreatedSinceAsync(
        Guid projectId,
        DateTime sinceUtc,
        CancellationToken ct
    ) => _db.WorkRequests.CountAsync(x => x.ProjectId == projectId && x.CreatedUtc >= sinceUtc, ct);
}
