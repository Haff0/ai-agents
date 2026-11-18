using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Memory;
using Hrm.Infrastructure.Pagination;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hrm.Infrastructure.Memory;

public sealed class EfProjectMemoryRepository(
    AppDbContext db,
    ITenantContext tenant,
    IOptions<ProjectMemoryOptions> options
) : IProjectMemoryRepository
{
    private static readonly SemaphoreSlim InMemoryGate = new(1, 1);

    public async Task<IReadOnlyList<ProjectMemoryNote>> ListAsync(
        Guid projectId,
        string? status,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        await db
            .ProjectMemoryNotes.AsNoTracking()
            .Where(x => x.ProjectId == projectId && (status == null || x.Status == status))
            .OrderByDescending(x => x.CreatedUtc)
            .ThenBy(x => x.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ProjectMemoryNote>> ListCursorAsync(
        Guid projectId,
        string? status,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) =>
        await db
            .ProjectMemoryNotes.AsNoTracking()
            .Where(n => n.ProjectId == projectId && (status == null || n.Status == status))
            .Seek(position)
            .ToArrayAsync(ct);

    public async Task<IReadOnlyList<ProjectMemoryNote>> ApprovedAsync(
        Guid projectId,
        CancellationToken ct
    ) =>
        await db
            .ProjectMemoryNotes.AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.Status == "approved")
            .OrderBy(x => x.Id)
            .Take(options.Value.MaxNotesPerProject)
            .ToListAsync(ct);

    public Task<ProjectMemoryNote?> GetAsync(Guid projectId, Guid noteId, CancellationToken ct) =>
        db.ProjectMemoryNotes.SingleOrDefaultAsync(
            x => x.ProjectId == projectId && x.Id == noteId,
            ct
        );

    public async Task<bool> AddAsync(ProjectMemoryNote note, CancellationToken ct)
    {
        var o = options.Value;
        o.Validate();
        if (!tenant.IsSystem && tenant.TenantId != note.TenantId)
            throw new MemoryConflictException();
        IDbContextTransaction? transaction = null;
        var relational = db.Database.IsRelational();
        if (!relational)
            await InMemoryGate.WaitAsync(ct);
        try
        {
            if (relational)
            {
                transaction = await db.Database.BeginTransactionAsync(ct);
                var hash = SHA256.HashData(
                    Encoding.UTF8.GetBytes($"memory/{note.TenantId:N}/{note.ProjectId:N}")
                );
                var key = BitConverter.ToInt64(hash, 0);
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock({key})",
                    ct
                );
            }
            var rows = db.ProjectMemoryNotes.Where(x =>
                x.TenantId == note.TenantId && x.ProjectId == note.ProjectId
            );
            if (
                !await db.Projects.AnyAsync(
                    x => x.TenantId == note.TenantId && x.Id == note.ProjectId,
                    ct
                )
                || await rows.AnyAsync(x => x.Fingerprint == note.Fingerprint, ct)
                || await rows.CountAsync(ct) >= o.MaxNotesPerProject
            )
                return false;
            var today = DateTime.UtcNow.Date;
            if (
                note.Source == "suggested"
                && await rows.CountAsync(x => x.Source == "suggested" && x.CreatedUtc >= today, ct)
                    >= o.MaxSuggestionsPerDay
            )
                return false;
            db.ProjectMemoryNotes.Add(note);
            await db.SaveChangesAsync(ct);
            if (transaction != null)
                await transaction.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }
            )
        {
            throw new MemoryConflictException();
        }
        finally
        {
            if (transaction != null)
                await transaction.DisposeAsync();
            if (!relational)
                InMemoryGate.Release();
        }
    }

    public async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new MemoryConflictException();
        }
    }
}
