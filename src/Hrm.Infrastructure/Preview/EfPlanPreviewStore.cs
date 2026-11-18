using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Preview;
using Hrm.Domain.Preview;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Preview;

public sealed class EfPlanPreviewStore(AppDbContext db, IOptions<PreviewOptions> options)
    : IPlanPreviewStore
{
    private static readonly SemaphoreSlim MemoryGate = new(1, 1);

    public Task<PlanPreview?> GetAsync(Guid id, CancellationToken ct) =>
        db.PlanPreviews.SingleOrDefaultAsync(x => x.Id == id, ct);

    public async Task<(PlanPreview Preview, bool Created)> BeginAsync(
        PlanPreview candidate,
        DateTime now,
        CancellationToken ct
    )
    {
        var relational = db.Database.IsRelational();
        IDbContextTransaction? transaction = null;
        if (!relational)
            await MemoryGate.WaitAsync(ct);
        try
        {
            if (relational)
            {
                transaction = await db.Database.BeginTransactionAsync(ct);
                var key = BitConverter.ToInt64(
                    SHA256.HashData(
                        Encoding.UTF8.GetBytes(
                            $"preview/{candidate.TenantId:N}/{candidate.ProjectId:N}"
                        )
                    ),
                    0
                );
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock({key})",
                    ct
                );
            }
            var rows = db.PlanPreviews.Where(x =>
                x.TenantId == candidate.TenantId && x.ProjectId == candidate.ProjectId
            );
            var cached = await rows.SingleOrDefaultAsync(
                x =>
                    x.CreatedBy == candidate.CreatedBy
                    && x.RequestHash == candidate.RequestHash
                    && x.ExpiresUtc > now,
                ct
            );
            if (cached != null)
                return (cached, false);
            var cutoff = now.AddDays(-1);
            if (relational)
                await rows.Where(x => x.ExpiresUtc < cutoff).ExecuteDeleteAsync(ct);
            else
                db.PlanPreviews.RemoveRange(
                    await rows.Where(x => x.ExpiresUtc < cutoff).ToListAsync(ct)
                );
            // Pending generation rows count too: bounded across restarts and concurrent callers.
            if (
                await rows.CountAsync(x => x.ExpiresUtc >= cutoff, ct)
                >= options.Value.MaxStoredPerProject
            )
                throw new PreviewException(
                    429,
                    "Preview storage limit reached; retry after old previews expire."
                );
            db.PlanPreviews.Add(candidate);
            await db.SaveChangesAsync(ct);
            if (transaction != null)
                await transaction.CommitAsync(ct);
            return (candidate, true);
        }
        finally
        {
            if (transaction != null)
                await transaction.DisposeAsync();
            if (!relational)
                MemoryGate.Release();
        }
    }

    public Task CompleteAsync(PlanPreview preview, CancellationToken ct) => db.SaveChangesAsync(ct);
}
