using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions;
using Hrm.Domain.Issues;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Tests.Issues;

public sealed class IssueQueueRecoveryTests
{
    [Fact]
    public async Task Blocked_report_backlog_cannot_starve_an_unrelated_intake()
    {
        using var rig = new IssueRig(); await rig.SeedAsync();
        await rig.DbAsync(async db =>
        {
            var work = new WorkRequest(Guid.NewGuid(), IssueSamples.Tenant, IssueSamples.Project, "Unrelated", "d", null, null, null);
            db.WorkRequests.Add(work);
            var old = rig.Time.GetUtcNow().UtcDateTime.AddDays(-1);
            for (var i = 1; i <= 105; i++)
            {
                var job = IssueQueueJob.Create(work.TenantId, work.ProjectId, IssueJobKind.Report, "github", "default", "blocked-" + i, "encrypted-placeholder", old, work.Id, i);
                if (i == 1) job.Fail(old, false, TimeSpan.Zero, "Http403");
                db.IssueQueueJobs.Add(job);
            }
            await db.SaveChangesAsync(); return 0;
        });
        await rig.AcceptAsync(); Assert.True(await rig.ProcessAsync());
        Assert.Equal(2, await rig.DbAsync(db => db.WorkRequests.CountAsync()));
    }
    [Fact]
    public async Task Shutdown_cancellation_releases_claim_without_consuming_an_attempt()
    {
        using var rig = new IssueRig(); await rig.SeedAsync(); await rig.AcceptAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Http.Responder = async (_, ct) => { entered.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); return IssueSamples.Json(new { }); };
        using var stop = new CancellationTokenSource(); var running = rig.ProcessAsync(stop.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        var job = Assert.Single(await rig.DbAsync(db => db.IssueQueueJobs.ToListAsync()));
        Assert.Equal(0, job.Attempts); Assert.Null(job.ClaimedUntilUtc); Assert.Equal(IssueJobStatus.Pending, job.Status);
    }
    [Fact]
    public async Task Reports_retry_in_sequence_with_RetryAfter_and_do_not_send_later_status_early()
    {
        var reporter = new RecordingReporter();
        using var rig = new IssueRig(customize: services => { services.RemoveAll<IIssueReporter>(); services.AddSingleton<IIssueReporter>(reporter); });
        await rig.SeedAsync(); await rig.AcceptAsync(); await rig.ProcessAsync();
        using (var scope = rig.Scope(IssueSamples.Tenant))
        {
            var repo = scope.ServiceProvider.GetRequiredService<IWorkRepository>();
            var work = await scope.ServiceProvider.GetRequiredService<AppDbContext>().WorkRequests.SingleAsync();
            work.MarkRunning(); await repo.UpdateAsync(work, default); work.MarkCompleted("not disclosed"); await repo.UpdateAsync(work, default);
        }
        await rig.ProcessAsync(); await rig.ProcessAsync(); Assert.False(await rig.ProcessAsync());
        Assert.Equal(new long[] { 1, 2 }, reporter.Sequences);
        var waiting = await rig.DbAsync(db => db.IssueQueueJobs.SingleAsync(j => j.Kind == IssueJobKind.Report && j.Sequence == 2));
        Assert.Equal(rig.Time.GetUtcNow().UtcDateTime.AddMinutes(10), waiting.NextAttemptUtc);
        rig.Time.Advance(TimeSpan.FromMinutes(10)); await rig.ProcessAsync(); await rig.ProcessAsync();
        Assert.Equal(new long[] { 1, 2, 2, 3 }, reporter.Sequences);
    }
    [Fact]
    public async Task Project_quota_rejects_before_receipt_event_or_report_is_staged()
    {
        using var rig = new IssueRig(); await rig.SeedAsync();
        await rig.DbAsync(async db =>
        {
            (await db.Projects.SingleAsync()).ReplaceSettings("""{"schemaVersion":1,"quota":{"maxQueuedRequests":1}}""");
            db.WorkRequests.Add(new WorkRequest(Guid.NewGuid(), IssueSamples.Tenant, IssueSamples.Project, "Existing queued", "d", null, null, null));
            await db.SaveChangesAsync(); return 0;
        });
        await rig.AcceptAsync(); await rig.ProcessAsync();
        Assert.Equal(1, await rig.DbAsync(db => db.WorkRequests.CountAsync()));
        Assert.Equal(0, await rig.DbAsync(db => db.ExternalIssueReceipts.CountAsync()));
        Assert.Equal(0, await rig.DbAsync(db => db.Set<Hrm.Infrastructure.Messaging.Outbox.OutboxMessage>().CountAsync()));
        Assert.Equal(IssueJobStatus.DeadLetter, (await rig.DbAsync(db => db.IssueQueueJobs.SingleAsync())).Status);
    }
    [Fact]
    public async Task Failed_creation_save_leaves_no_receipt_request_event_or_queued_report()
    {
        using var rig = new IssueRig(interceptor: new RejectCreation()); await rig.SeedAsync(); await rig.AcceptAsync(); await rig.ProcessAsync();
        Assert.Equal(0, await rig.DbAsync(db => db.WorkRequests.CountAsync()));
        Assert.Equal(0, await rig.DbAsync(db => db.ExternalIssueReceipts.CountAsync()));
        Assert.Equal(0, await rig.DbAsync(db => db.Set<Hrm.Infrastructure.Messaging.Outbox.OutboxMessage>().CountAsync()));
        Assert.Equal(0, await rig.DbAsync(db => db.IssueQueueJobs.CountAsync(j => j.Kind == IssueJobKind.Report)));
        Assert.Equal(IssueJobStatus.Pending, (await rig.DbAsync(db => db.IssueQueueJobs.SingleAsync())).Status);
    }
    private sealed class RecordingReporter : IIssueReporter
    {
        public string System => "github";
        public List<long> Sequences { get; } = [];
        public Task ReportAsync(IncomingIssue issue, IssueConnection connection, IssueReportSnapshot report, string? workRequestUrl, CancellationToken ct)
        {
            Sequences.Add(report.Sequence);
            if (report.Sequence == 2 && Sequences.Count(s => s == 2) == 1) throw new IssueTrackerException(true, 429, TimeSpan.FromMinutes(10));
            return Task.CompletedTask;
        }
    }
    private sealed class RejectCreation : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<WorkRequest>().Any(e => e.State == EntityState.Added)) throw new IOException("Simulated DB interruption");
            return ValueTask.FromResult(result);
        }
    }
}
