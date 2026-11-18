using Hrm.Application.Abstractions.Workspace;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Workspace;

public sealed class WorkspaceActivity(AppDbContext db, TimeProvider time) : IWorkspaceActivity
{
    public async Task<bool> IsActiveAsync(Guid ownerId, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var work = await db
            .WorkRequests.AsNoTracking()
            .SingleOrDefaultAsync(w => w.Id == ownerId, ct);
        // Lease reaper finalization is authoritative even if a crashed child run still says Running.
        if (work != null)
            return !work.IsTerminal || work.LeaseExpiresUtc > now;
        return await db
            .AgentRuns.AsNoTracking()
            .AnyAsync(
                r =>
                    (r.Id == ownerId || r.WorkRequestId == ownerId)
                    && (
                        r.Status == AgentRunStatus.Running
                        || r.Status == AgentRunStatus.WaitingForProvider
                    ),
                ct
            );
    }
}
