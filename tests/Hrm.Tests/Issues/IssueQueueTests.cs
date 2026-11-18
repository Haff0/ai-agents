using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Domain.Issues;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Issues;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Issues;

public sealed class IssueQueueTests
{
    [Fact]
    public async Task Inbox_is_encrypted_durable_and_repeated_deliveries_or_same_issue_create_one_request()
    {
        using var rig = new IssueRig(); await rig.SeedAsync();
        await rig.AcceptAsync(); await rig.AcceptAsync(); await rig.AcceptAsync("delivery-2");
        var jobs = await rig.DbAsync(db => db.IssueQueueJobs.ToListAsync()); Assert.Equal(2, jobs.Count);
        Assert.All(jobs, j => { Assert.StartsWith("v1.", j.Payload); Assert.DoesNotContain("Untrusted acceptance", j.Payload); });
        Assert.Equal(0, await rig.DbAsync(db => db.WorkRequests.CountAsync()));
        Assert.True(await rig.ProcessAsync()); Assert.True(await rig.ProcessAsync());
        var work = Assert.Single(await rig.DbAsync(db => db.WorkRequests.ToListAsync()));
        Assert.Equal("https://github.com/org/repo", work.RepoUrl); Assert.Equal("reviewed-branch", work.Branch);
        Assert.Contains("untrusted issue content", work.Description); Assert.Equal("org/repo#17", work.ExternalRef!.Key);
        Assert.Single(await rig.DbAsync(db => db.ExternalIssueReceipts.ToListAsync()));
        Assert.Single(await rig.DbAsync(db => db.Set<Hrm.Infrastructure.Messaging.Outbox.OutboxMessage>().ToListAsync()));
        Assert.Single(await rig.DbAsync(db => db.IssueQueueJobs.Where(j => j.Kind == IssueJobKind.Report).ToListAsync()));
        Assert.All(await rig.DbAsync(db => db.IssueQueueJobs.Where(j => j.Kind == IssueJobKind.Intake).ToListAsync()), j =>
        { Assert.Equal(IssueJobStatus.Completed, j.Status); Assert.Empty(j.Payload); });
        Assert.Empty(await rig.DbAsync(db => db.WorkRequests.ToListAsync(), Guid.NewGuid()));
        Assert.Empty(await rig.DbAsync(db => db.IssueQueueJobs.ToListAsync(), Guid.NewGuid()));
        Assert.Empty(await rig.DbAsync(db => db.ExternalIssueReceipts.ToListAsync(), Guid.NewGuid()));
        using var scope = rig.Scope(IssueSamples.Tenant);
        var dto = await scope.ServiceProvider.GetRequiredService<GetWorkRequestHandler>().HandleResultAsync(work.Id, default);
        Assert.Equal(work.ExternalRef.Url, dto!.ExternalRef!.Url);
    }
    [Fact]
    public async Task Receipt_survives_hard_delete_and_prevents_old_issue_reimport()
    {
        using var rig = new IssueRig(); await rig.SeedAsync(); await rig.AcceptAsync(); await rig.ProcessAsync();
        await rig.DbAsync(async db => { db.WorkRequests.RemoveRange(db.WorkRequests); await db.SaveChangesAsync(); return 0; });
        await rig.AcceptAsync("fresh-delivery-after-delete");
        Assert.Equal(1, await rig.DbAsync(db => db.IssueQueueJobs.CountAsync(j => j.Kind == IssueJobKind.Intake)));
        Assert.Equal(0, await rig.DbAsync(db => db.WorkRequests.CountAsync()));
        Assert.Single(await rig.DbAsync(db => db.ExternalIssueReceipts.ToListAsync()));
    }
    [Fact]
    public async Task Current_permission_removed_or_binding_changed_prevents_execution()
    {
        using var rig = new IssueRig(); await rig.SeedAsync(); await rig.AcceptAsync();
        rig.Http.Responder = (_, _) => Task.FromResult(IssueSamples.Json(new { permission = "read" }));
        await rig.ProcessAsync(); Assert.Equal(0, await rig.DbAsync(db => db.WorkRequests.CountAsync()));
        Assert.Single(rig.Http.Calls);
        await rig.AcceptAsync("new-delivery"); rig.Policy.Connections[0].Bindings[0].AllowedActors.Clear();
        await rig.ProcessAsync();
        Assert.Contains(await rig.DbAsync(db => db.IssueQueueJobs.ToListAsync()), j => j.Status == IssueJobStatus.DeadLetter && j.LastError == "PolicyOrConfiguration");
        Assert.Equal(0, await rig.DbAsync(db => db.WorkRequests.CountAsync()));
    }
    [Fact]
    public async Task Backoff_and_lease_recovery_do_not_lose_intake_or_retry_inline()
    {
        using var rig = new IssueRig(); await rig.SeedAsync(); await rig.AcceptAsync();
        await rig.DbAsync(async db => { (await db.IssueQueueJobs.SingleAsync()).Claim(rig.Time.GetUtcNow().UtcDateTime); await db.SaveChangesAsync(); return 0; });
        Assert.False(await rig.ProcessAsync()); rig.Time.Advance(TimeSpan.FromMinutes(6));
        rig.Http.Always(System.Net.HttpStatusCode.TooManyRequests);
        Assert.True(await rig.ProcessAsync()); Assert.Single(rig.Http.Calls);
        var job = Assert.Single(await rig.DbAsync(db => db.IssueQueueJobs.ToListAsync()));
        Assert.Equal(2, job.Attempts); Assert.Equal(IssueJobStatus.Pending, job.Status); Assert.Equal("Http429", job.LastError);
        Assert.True(job.NextAttemptUtc > rig.Time.GetUtcNow().UtcDateTime); Assert.False(await rig.ProcessAsync());
    }
    [Fact]
    public async Task Repository_snapshots_status_and_PR_once_and_dead_letter_blocks_later_reports()
    {
        using var rig = new IssueRig(); await rig.SeedAsync(); await rig.AcceptAsync(); await rig.ProcessAsync();
        using (var scope = rig.Scope(IssueSamples.Tenant))
        {
            var repo = scope.ServiceProvider.GetRequiredService<IWorkRepository>();
            var work = await scope.ServiceProvider.GetRequiredService<AppDbContext>().WorkRequests.SingleAsync();
            work.MarkRunning(); await repo.UpdateAsync(work, default); await repo.UpdateAsync(work, default);
            work.SetPullRequest("https://github.com/org/repo/pull/45", 45, "open"); await repo.UpdateAsync(work, default);
            work.MarkCompleted("secret AI summary"); await repo.UpdateAsync(work, default);
        }
        var reports = await rig.DbAsync(db => db.IssueQueueJobs.Where(j => j.Kind == IssueJobKind.Report).OrderBy(j => j.Sequence).ToListAsync());
        Assert.Equal(new long[] { 1, 2, 3, 4 }, reports.Select(j => j.Sequence));
        var protector = rig.Services.GetRequiredService<INotificationSecretProtector>();
        Assert.Equal(new[] { "Queued", "Running", "Running", "Completed" }, reports.Select(j => JsonSerializer.Deserialize<IssueReportSnapshot>(protector.Unprotect(j.Payload, "issue-report"))!.Status));
        Assert.All(reports, j => Assert.DoesNotContain("secret AI summary", protector.Unprotect(j.Payload, "issue-report")));
        await rig.DbAsync(async db => { (await db.IssueQueueJobs.SingleAsync(j => j.Id == reports[0].Id)).Fail(rig.Time.GetUtcNow().UtcDateTime, false, TimeSpan.Zero, "Http403"); await db.SaveChangesAsync(); return 0; });
        Assert.False(await rig.ProcessAsync());
        rig.Time.Advance(TimeSpan.FromDays(30));
        using var purge = rig.Scope(); await purge.ServiceProvider.GetRequiredService<IssueIntakeProcessor>().PurgeAsync(default);
        Assert.Equal(4, await rig.DbAsync(db => db.IssueQueueJobs.CountAsync())); // dead letter and its pending successors remain
        Assert.Single(await rig.DbAsync(db => db.ExternalIssueReceipts.ToListAsync()));
    }
    [Fact]
    public async Task Stale_repository_update_rejects_status_and_clears_staged_entities()
    {
        using var rig = new IssueRig(); await rig.SeedAsync(); await rig.AcceptAsync(); await rig.ProcessAsync();
        using var a = rig.Scope(IssueSamples.Tenant); using var b = rig.Scope(IssueSamples.Tenant);
        var dbA = a.ServiceProvider.GetRequiredService<AppDbContext>(); var dbB = b.ServiceProvider.GetRequiredService<AppDbContext>();
        var first = await dbA.WorkRequests.SingleAsync(); var stale = await dbB.WorkRequests.SingleAsync();
        first.MarkRunning(); await a.ServiceProvider.GetRequiredService<IWorkRepository>().UpdateAsync(first, default);
        stale.RequestCancel(); await Assert.ThrowsAsync<ConcurrencyConflictException>(() => b.ServiceProvider.GetRequiredService<IWorkRepository>().UpdateAsync(stale, default));
        Assert.Equal(WorkRequestStatus.Running, (await rig.DbAsync(db => db.WorkRequests.SingleAsync())).Status);
        // InMemory provider is not transaction-capable; SQL atomic rollback is part of deferred PostgreSQL acceptance.
        Assert.Empty(dbB.ChangeTracker.Entries());
    }
}
