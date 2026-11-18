using Hrm.Application.Abstractions.Indexing;
using Hrm.Domain.Indexing;
using Hrm.Infrastructure.Pagination;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Indexing;

/// <summary>
/// Job và trạng thái chỉ mục nằm trong Postgres qua <see cref="AppDbContext"/> (scoped, đã lọc theo tenant).
/// Dùng chung DbContext với <c>IEventOutbox</c> nên <see cref="AddAsync"/> lưu job cùng transaction với sự kiện đã xếp hàng.
/// </summary>
public sealed class EfIndexJobRepository : IIndexJobRepository
{
    private readonly AppDbContext _db;

    public EfIndexJobRepository(AppDbContext db) => _db = db;

    public async Task AddAsync(CodeIndexJob job, CancellationToken ct)
    {
        _db.Set<CodeIndexJob>().Add(job);
        await _db.SaveChangesAsync(ct);
    }

    public Task<CodeIndexJob?> GetAsync(Guid id, CancellationToken ct) =>
        _db.Set<CodeIndexJob>().FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task UpdateAsync(CodeIndexJob job, CancellationToken ct)
    {
        if (_db.Entry(job).State == EntityState.Detached)
            _db.Set<CodeIndexJob>().Update(job);
        await _db.SaveChangesAsync(ct);
    }

    public Task<CodeIndexJob?> FindActiveAsync(
        Guid projectId,
        string repoKey,
        string branch,
        CancellationToken ct
    ) =>
        _db.Set<CodeIndexJob>()
            .Where(x =>
                x.ProjectId == projectId
                && x.RepoKey == repoKey
                && x.Branch == branch
                && (x.Status == CodeIndexJobStatus.Queued || x.Status == CodeIndexJobStatus.Running)
            )
            .OrderByDescending(x => x.CreatedUtc)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<CodeIndexJob>> ListCursorAsync(
        Guid projectId,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) =>
        await _db
            .CodeIndexJobs.AsNoTracking()
            .Where(j => j.ProjectId == projectId)
            .Seek(position)
            .ToArrayAsync(ct);

    public async Task<IReadOnlyList<CodeIndexJob>> ListAsync(
        Guid projectId,
        int take,
        CancellationToken ct
    ) =>
        await _db.Set<CodeIndexJob>()
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .OrderByDescending(x => x.CreatedUtc)
            .Take(Math.Clamp(take, 1, 100))
            .ToListAsync(ct);

    public Task<CodeIndexState?> GetStateAsync(
        Guid projectId,
        string repoKey,
        string branch,
        CancellationToken ct
    ) =>
        _db.Set<CodeIndexState>()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.ProjectId == projectId && x.RepoKey == repoKey && x.Branch == branch,
                ct
            );

    public async Task SaveStateAsync(CodeIndexState state, CancellationToken ct)
    {
        var tracked = await _db.Set<CodeIndexState>()
            .FirstOrDefaultAsync(x => x.Id == state.Id, ct);
        if (tracked is null)
        {
            // Có thể đã có hàng cùng khoá nghiệp vụ nhưng khác Id (hai tiến trình cùng tạo lần đầu): cập nhật hàng đó.
            var sameKey = await _db.Set<CodeIndexState>()
                .FirstOrDefaultAsync(
                    x =>
                        x.ProjectId == state.ProjectId
                        && x.RepoKey == state.RepoKey
                        && x.Branch == state.Branch,
                    ct
                );
            if (sameKey is null)
            {
                _db.Set<CodeIndexState>().Add(state);
            }
            else
            {
                sameKey.MarkIndexed(state.LastIndexedCommit, state.LastChunksUpserted);
            }
        }
        else if (!ReferenceEquals(tracked, state))
        {
            tracked.MarkIndexed(state.LastIndexedCommit, state.LastChunksUpserted);
        }

        await _db.SaveChangesAsync(ct);
    }
}
