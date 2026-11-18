using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Diagnostics;

public sealed class RunArtifactRetentionTarget(AppDbContext db, IArtifactStore store) : IRetentionTarget
{
    public string Name => "run-artifacts";
    public async Task<int> PurgeAsync(RetentionContext context, CancellationToken ct)
    {
        if (context.ArtifactCutoffUtc is not { } cutoff) return 0;
        var eligible = db.RunArtifacts.AsNoTracking().Where(a => a.UpdatedUtc < cutoff
            && !db.AgentRuns.Any(r => r.Id == a.RunId && (r.Status == AgentRunStatus.Running || r.EndedUtc == null || r.EndedUtc >= cutoff))
            && !db.WorkRequests.Any(w => w.Id == a.WorkRequestId && w.Status != WorkRequestStatus.Completed
                && w.Status != WorkRequestStatus.Failed && w.Status != WorkRequestStatus.Cancelled));
        if (context.DryRun) return await eligible.CountAsync(ct);
        var count = 0;
        while (true)
        {
            var batch = await eligible.OrderBy(a => a.UpdatedUtc).ThenBy(a => a.Id).Take(context.Options.BatchSize).ToListAsync(ct);
            if (batch.Count == 0) return count;
            foreach (var artifact in batch)
            {
                await store.DeleteAsync(new(artifact.TenantId, artifact.ProjectId, artifact.WorkRequestId, artifact.RunId), artifact.Name, ct);
                count++;
            }
        }
    }
}
