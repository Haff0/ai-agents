using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Plans;

/// <summary>
/// Retention của PlanRun (plan 055 phase 1/18): PlanRun đã kết thúc (Completed/Failed/Cancelled) quá
/// <c>CompletedRequestDays</c> bị xoá cùng DAG, PackageRun và sự kiện của nó. PlanRun còn sống không bao giờ bị dọn.
/// </summary>
public sealed class PlanRunRetentionTarget(AppDbContext db) : IRetentionTarget
{
    private const int Batch = 200;

    public string Name => "plan-runs";

    public async Task<int> PurgeAsync(RetentionContext context, CancellationToken ct)
    {
        if (context.Options.CompletedRequest is not { } age)
            return 0; // chính sách giữ vĩnh viễn
        var cutoff = context.NowUtc - age;
        var query = db.PlanRuns.Where(r =>
            (
                r.State == PlanRunState.Completed
                || r.State == PlanRunState.Failed
                || r.State == PlanRunState.Cancelled
            )
            && r.UpdatedUtc < cutoff
        );
        if (context.DryRun)
            return await query.CountAsync(ct).ConfigureAwait(false);

        var total = 0;
        while (true)
        {
            var runs = await query
                .OrderBy(r => r.UpdatedUtc)
                .Take(Batch)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            if (runs.Count == 0)
                return total;
            var ids = runs.Select(r => r.Id).ToList();
            // Xoá tường minh con trước để không phụ thuộc cascade của provider.
            db.PlanRunEvents.RemoveRange(
                await db
                    .PlanRunEvents.Where(e => ids.Contains(e.PlanRunId))
                    .ToListAsync(ct)
                    .ConfigureAwait(false)
            );
            db.PackageRuns.RemoveRange(
                await db
                    .PackageRuns.Where(p => ids.Contains(p.PlanRunId))
                    .ToListAsync(ct)
                    .ConfigureAwait(false)
            );
            db.PlanRunDags.RemoveRange(
                await db
                    .PlanRunDags.Where(d => ids.Contains(d.PlanRunId))
                    .ToListAsync(ct)
                    .ConfigureAwait(false)
            );
            db.PlanRuns.RemoveRange(runs);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            total += runs.Count;
        }
    }
}
