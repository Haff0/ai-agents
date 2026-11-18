using Hrm.Application.Abstractions;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Repositories;

public sealed class WorkRepository : IWorkRepository
{
    private readonly AppDbContext _db;
    private readonly Hrm.Application.Abstractions.Issues.IIssueReportOutbox? _issues;

    public WorkRepository(
        AppDbContext db,
        Hrm.Application.Abstractions.Issues.IIssueReportOutbox? issues = null
    )
    {
        _db = db;
        _issues = issues;
    }

    public async Task AddAsync(WorkRequest entity, CancellationToken ct)
    {
        _db.WorkRequests.Add(entity);
        if (entity.ReposJson is not null)
            foreach (
                var target in System.Text.Json.JsonSerializer.Deserialize<Hrm.Domain.Repositories.RepoTarget[]>(
                    entity.ReposJson
                ) ?? []
            )
                _db.WorkRequestRepos.Add(
                    Hrm.Domain.Repositories.WorkRequestRepo.Create(
                        entity.TenantId,
                        entity.Id,
                        target
                    )
                );
        _issues?.Stage(entity);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<Hrm.Domain.Repositories.WorkRequestRepo>> GetRepositoriesAsync(
        Guid id,
        CancellationToken ct
    ) =>
        await _db
            .WorkRequestRepos.AsNoTracking()
            .Where(r => r.WorkRequestId == id)
            .OrderBy(r => r.Alias)
            .ToListAsync(ct);

    public Task<WorkRequest?> GetAsync(Guid id, CancellationToken ct) =>
        _db.WorkRequests.FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task UpdateAsync(WorkRequest entity, CancellationToken ct)
    {
        if (_db.Entry(entity).State == EntityState.Detached)
            _db.WorkRequests.Update(entity);
        try
        {
            if (
                entity.ReposJson is not null
                && entity.Status == WorkRequestStatus.Queued
                && _db.Entry(entity).Property(w => w.Status).OriginalValue
                    is WorkRequestStatus.Failed
                        or WorkRequestStatus.Cancelled
            )
                foreach (
                    var row in await _db
                        .WorkRequestRepos.Where(r => r.WorkRequestId == entity.Id)
                        .ToListAsync(ct)
                )
                {
                    if (row.State == "Running")
                        row.Block("Previous attempt interrupted");
                    row.ResetBlocked();
                }
            _issues?.Stage(entity);
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // Bên khác đã đổi request này. Bỏ toàn bộ thực thể đang theo dõi (kể cả Outbox đã staged cho lần lưu hỏng)
            // để lần GetAsync kế tiếp đọc bản mới từ DB thay vì trả bản cũ đang bị cache trong context.
            _db.ChangeTracker.Clear();
            throw new ConcurrencyConflictException(
                $"WorkRequest {entity.Id} đã bị thay đổi bởi tiến trình khác.",
                ex
            );
        }
    }

    public async Task AddRunAsync(AgentRun run, CancellationToken ct)
    {
        _db.AgentRuns.Add(run);
        await _db.SaveChangesAsync(ct);
    }

    public async Task UpdateRunAsync(AgentRun run, CancellationToken ct)
    {
        var tracked = _db.AgentRuns.Local.FirstOrDefault(r => r.Id == run.Id);
        if (tracked is not null && !ReferenceEquals(tracked, run))
            _db.Entry(tracked).CurrentValues.SetValues(run);
        else if (_db.Entry(run).State == EntityState.Detached)
            _db.AgentRuns.Update(run);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<(
        WorkRequestStatus Status,
        string? Summary,
        DateTime UpdatedUtc
    )?> GetStatusAsync(Guid id, CancellationToken ct)
    {
        var row = await _db
            .WorkRequests.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new
            {
                x.Status,
                x.Summary,
                x.UpdatedUtc,
            })
            .FirstOrDefaultAsync(ct);
        return row is null ? null : (row.Status, row.Summary, row.UpdatedUtc);
    }

    public Task<WorkRequest?> GetByIdempotencyKeyAsync(string key, CancellationToken ct) =>
        _db.WorkRequests.AsNoTracking().FirstOrDefaultAsync(x => x.IdempotencyKey == key, ct);

    public async Task<(IReadOnlyList<WorkRequest> Items, int Total)> ListAsync(
        WorkRequestStatus? status,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        var q = _db.WorkRequests.AsNoTracking().AsQueryable();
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

    public async Task<IReadOnlyList<RepairAttempt>> GetRepairAttemptsAsync(
        Guid workRequestId,
        CancellationToken ct
    ) =>
        await _db
            .RepairAttempts.AsNoTracking()
            .Where(x => x.WorkRequestId == workRequestId)
            .OrderBy(x => x.StartedUtc)
            .ThenBy(x => x.Index)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CandidateRun>> GetCandidatesAsync(
        Guid workRequestId,
        CancellationToken ct
    ) =>
        await _db
            .CandidateRuns.AsNoTracking()
            .Where(c => c.WorkRequestId == workRequestId)
            .OrderBy(c => c.StartedUtc)
            .ThenBy(c => c.Index)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ReviewRound>> GetReviewRoundsAsync(
        Guid workRequestId,
        CancellationToken ct
    ) =>
        await _db
            .ReviewRounds.AsNoTracking()
            .Where(r => r.WorkRequestId == workRequestId)
            .OrderBy(r => r.Index)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AgentRun>> GetRunsAsync(
        Guid workRequestId,
        CancellationToken ct
    ) =>
        await _db
            .AgentRuns.AsNoTracking()
            .Where(x => x.WorkRequestId == workRequestId)
            .OrderBy(x => x.StartedUtc)
            .ToListAsync(ct);
}
