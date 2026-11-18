using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Reviews;

/// <summary>Remove completed feedback/diffs/replies after 30 days; keep deduplication IDs until the parent is hard-deleted.</summary>
public sealed class ReviewRetentionTarget(AppDbContext db) : IRetentionTarget
{
    public string Name => "pr-review-feedback";

    public async Task<int> PurgeAsync(RetentionContext context, CancellationToken ct)
    {
        var cutoff = context.NowUtc.AddDays(-30);
        if (context.DryRun)
            return await db.ReviewRounds.CountAsync(
                    r =>
                        r.State == ReviewRoundState.Completed
                        && r.UpdatedUtc < cutoff
                        && (
                            r.FeedbackJson != "[]"
                            || r.ClassificationJson != null
                            || r.Snapshot != null
                        ),
                    ct
                )
                + await db.ReviewReceipts.CountAsync(
                    r => r.Delivered && r.CreatedUtc < cutoff && r.Reply != null,
                    ct
                );
        var count = 0;
        while (true)
        {
            var rounds = await db
                .ReviewRounds.Where(r =>
                    r.State == ReviewRoundState.Completed
                    && r.UpdatedUtc < cutoff
                    && (
                        r.FeedbackJson != "[]" || r.ClassificationJson != null || r.Snapshot != null
                    )
                )
                .OrderBy(r => r.UpdatedUtc)
                .Take(context.Options.BatchSize)
                .ToListAsync(ct);
            var replies = await db
                .ReviewReceipts.Where(r => r.Delivered && r.CreatedUtc < cutoff && r.Reply != null)
                .OrderBy(r => r.CreatedUtc)
                .Take(context.Options.BatchSize)
                .ToListAsync(ct);
            count += rounds.Count + replies.Count;
            if (context.DryRun || rounds.Count + replies.Count == 0)
                return count;
            foreach (var round in rounds)
                round.PurgeContent();
            foreach (var receipt in replies)
                receipt.PurgeReply();
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }
}
