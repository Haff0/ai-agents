using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.MultiRepo;

/// <summary>Only observes linked PRs. It never merges or runs a provider.</summary>
public sealed class LinkedPullRequestSynchronizer(AppDbContext db, IMultiRepoAccess access)
{
    public async Task RefreshAsync(Guid workRequestId, CancellationToken ct)
    {
        var parent = await db.WorkRequests.SingleOrDefaultAsync(w => w.Id == workRequestId, ct);
        if (parent is null || !parent.IsTerminal || parent.ReposJson is null)
            return;
        var rows = await db
            .WorkRequestRepos.Where(r =>
                r.WorkRequestId == workRequestId && r.PullRequestNumber != null
            )
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            if (row.PullRequestState is "closed" or "merged")
                continue;
            var state = await access
                .Host(parent.TenantId, parent.ProjectId, row.RepoUrl)
                .GetPullRequestStateAsync(row.RepoUrl, row.PullRequestNumber!.Value, ct);
            if (state is not ("open" or "changes_requested" or "closed" or "merged"))
                throw new MultiRepoException("Unsupported linked PR state.");
            row.UpdatePullRequest(state);
            if (
                row.Role == "primary"
                && (parent.PullRequestUrl != row.PullRequestUrl || parent.PullRequestState != state)
            )
                parent.SetPullRequest(row.PullRequestUrl!, row.PullRequestNumber.Value, state);
            await db.SaveChangesAsync(ct);
        }
    }
}
