using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Schedules;
using Hrm.Application.Features.Schedules;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Schedules;

public sealed class ScheduleTriggerTests
{
    [Fact]
    public async Task AcceptedScheduleRecordsCreatorSoIndependentApprovalCanProceed()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var schedule = await rig.Create();
        var run = await rig.Fire(schedule.Id, "approve");
        using var scope = rig.Scope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var work = await db.WorkRequests.SingleAsync(w => w.Id == run.WorkRequestId);
        work.MarkRunning();
        await db.SaveChangesAsync();
        var approvals =
            sp.GetRequiredService<Hrm.Application.Features.Approvals.IApprovalService>();
        await approvals.RequestPlanAsync(work, "Maintenance plan", default);
        var pending = (await approvals.GetLatestAsync(work.Id, default))!;
        var self = await approvals.DecideAsync(
            work.Id,
            pending.SnapshotHash,
            true,
            "owner",
            null,
            "test",
            default
        );
        Assert.Equal(
            Hrm.Application.Features.Approvals.ApprovalOperationOutcome.Forbidden,
            self.Outcome
        );
        var independent = await approvals.DecideAsync(
            work.Id,
            pending.SnapshotHash,
            true,
            "independent-reviewer",
            null,
            "test",
            default
        );
        Assert.Equal(
            Hrm.Application.Features.Approvals.ApprovalOperationOutcome.Ok,
            independent.Outcome
        );
        Assert.Equal(WorkRequestStatus.Queued, work.Status);
    }

    [Fact]
    public async Task TwoWorkerScansProduceOneAtomicRequestRunOutboxAndAudit()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var schedule = await rig.Create();
        rig.Time.Advance(TimeSpan.FromMinutes(1));
        await Task.WhenAll(
            Task.Run(() => rig.Worker().RunOnceAsync(default)),
            Task.Run(() => rig.Worker().RunOnceAsync(default))
        );
        using var scope = rig.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = Assert.Single(await db.WorkRequests.ToListAsync());
        var run = Assert.Single(await db.ScheduleRuns.ToListAsync());
        var envelope = Assert.Single(await db.Set<OutboxMessage>().ToListAsync());
        var created =
            System.Text.Json.JsonSerializer.Deserialize<Hrm.Contracts.Events.WorkRequestCreatedEvent>(
                envelope.Payload,
                new System.Text.Json.JsonSerializerOptions(
                    System.Text.Json.JsonSerializerDefaults.Web
                )
            )!;
        Assert.Equal(RunTriggerSources.Schedule, created.TriggerSource);
        Assert.Single(await db.AuditEntries.Where(a => a.Action == "schedule.fire").ToListAsync());
        Assert.Equal(work.Id, run.WorkRequestId);
        Assert.Equal(schedule.Id, work.ScheduleId);
        Assert.Equal(run.Id, work.ScheduleRunId);
        Assert.Equal("scheduled", work.Source);
        Assert.Equal(schedule.RepoUrl, work.RepoUrl);
        Assert.Equal("main", work.Branch);
        Assert.True((await rig.Load(schedule.Id)).NextRunUtc > rig.Time.GetUtcNow().UtcDateTime);
    }

    [Fact]
    public async Task ConcurrentManualReplayReturnsSameRun_AndDifferentKeyCannotOverlap()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create();
        var runs = await Task.WhenAll(
            Task.Run(() => rig.Fire(s.Id, "same")),
            Task.Run(() => rig.Fire(s.Id, "same"))
        );
        Assert.Equal(runs[0].Id, runs[1].Id);
        var blocked = await rig.Fire(s.Id, "other");
        Assert.Equal("Skipped", blocked.Outcome);
        Assert.Equal("PreviousRunOrPullRequestActive", blocked.Reason);
        Assert.Equal(s.NextRunUtc, (await rig.Load(s.Id)).NextRunUtc);
        using var scope = rig.Scope();
        Assert.Equal(
            1,
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().WorkRequests.CountAsync()
        );
    }

    [Fact]
    public async Task MissedCronIsCoalescedAndAwaitingApprovalBlocksFollowingOccurrence()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create();
        rig.Time.Advance(TimeSpan.FromHours(10));
        await rig.Worker().RunOnceAsync(default);
        using (var scope = rig.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var run = Assert.Single(await db.ScheduleRuns.ToListAsync());
            Assert.Equal(s.NextRunUtc, run.FiredUtc);
            await rig.SetStatus(run.WorkRequestId!.Value, approval: true);
        }
        rig.Time.Advance(TimeSpan.FromMinutes(1));
        await rig.Worker().RunOnceAsync(default);
        using var check = rig.Scope();
        var rows = await check
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .ScheduleRuns.OrderBy(x => x.CreatedUtc)
            .ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Skipped", rows[1].Outcome);
    }

    [Theory]
    [InlineData("open", false, true)]
    [InlineData("unknown", false, true)]
    [InlineData("closed", false, false)]
    [InlineData("merged", false, false)]
    [InlineData("closed", true, true)]
    public async Task OpenPullRequestUsesHostObservationAndFailsClosed(
        string state,
        bool fail,
        bool blocked
    )
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create();
        var first = await rig.Fire(s.Id, "first");
        await rig.SetStatus(first.WorkRequestId!.Value, pr: true);
        rig.Host.State = state;
        rig.Host.Fail = fail;
        var next = await rig.Fire(s.Id, "next");
        Assert.Equal(blocked ? "Skipped" : "Queued", next.Outcome);
        Assert.Equal(1, rig.Host.Reads);
    }

    [Fact]
    public async Task ThreeTerminalFailuresDisableExactlyOnce_AndReenableResetsStreak()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create(perMonth: 20);
        for (var i = 0; i < 3; i++)
        {
            var run = await rig.Fire(s.Id, "fail-" + i);
            await rig.SetStatus(run.WorkRequestId!.Value, failed: true);
            await rig.Worker().RunOnceAsync(default);
            await rig.Worker().RunOnceAsync(default);
            Assert.Equal(i + 1, (await rig.Load(s.Id)).ConsecutiveFailures);
        }
        var disabled = await rig.Load(s.Id);
        Assert.False(disabled.Enabled);
        Assert.Null(disabled.NextRunUtc);
        Assert.Equal("Disabled", (await rig.Fire(s.Id, "disabled")).Reason);
        disabled = await rig.Load(s.Id);
        using var scope = rig.Scope();
        var enabled = await scope
            .ServiceProvider.GetRequiredService<ScheduleManagement>()
            .PatchAsync(s.Id, new(disabled.Revision, Enabled: true), default);
        Assert.True(enabled.Enabled);
        Assert.Equal(0, enabled.ConsecutiveFailures);
    }

    [Fact]
    public async Task SuccessfulCompletionResetsStreak_AndDisabledScheduleStillReconciles()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create();
        var first = await rig.Fire(s.Id, "fail");
        await rig.SetStatus(first.WorkRequestId!.Value, failed: true);
        await rig.Worker().RunOnceAsync(default);
        var second = await rig.Fire(s.Id, "success");
        var current = await rig.Load(s.Id);
        using (var scope = rig.Scope())
            await scope
                .ServiceProvider.GetRequiredService<ScheduleManagement>()
                .PatchAsync(s.Id, new(current.Revision, Enabled: false), default);
        await rig.SetStatus(second.WorkRequestId!.Value);
        await rig.Worker().RunOnceAsync(default);
        Assert.Equal(0, (await rig.Load(s.Id)).ConsecutiveFailures);
        using var check = rig.Scope();
        Assert.Equal(
            2,
            await check
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .ScheduleRuns.CountAsync(r => r.FinishedUtc != null)
        );
    }

    [Fact]
    public async Task MonthlyCommittedAllocationsRemainAfterCompletion_AndResetInNextUtcMonth()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create(perRun: 2, perMonth: 2);
        var first = await rig.Fire(s.Id, "first");
        await rig.SetStatus(first.WorkRequestId!.Value);
        var skip = await rig.Fire(s.Id, "spent");
        Assert.Equal("BudgetExceeded", skip.Reason);
        Assert.Null(skip.WorkRequestId);
        rig.Time.Advance(TimeSpan.FromDays(15));
        var next = await rig.Fire(s.Id, "november");
        Assert.NotNull(next.WorkRequestId);
        Assert.Equal(11, next.BudgetMonthUtc.Month);
        using var scope = rig.Scope();
        Assert.Equal(
            2,
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().WorkRequests.CountAsync()
        );
    }

    [Fact]
    public async Task CostDisabledAtFiringFailsWithoutRequestAndEventuallyDisablesSchedule()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create();
        rig.Services.GetRequiredService<IOptions<CostOptions>>().Value.Enabled = false;
        for (var i = 0; i < 3; i++)
        {
            var run = await rig.Fire(s.Id, "disabled-" + i);
            Assert.Equal("CostTrackingDisabled", run.Reason);
        }
        Assert.False((await rig.Load(s.Id)).Enabled);
        using var scope = rig.Scope();
        Assert.Empty(
            await scope
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .WorkRequests.ToListAsync()
        );
    }

    [Fact]
    public async Task ProjectQuotaSkipsWithoutFailureOrRequest()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create();
        using (var scope = rig.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var p = await db.Projects.SingleAsync();
            p.ReplaceSettings(
                "{\"schemaVersion\":1,\"git\":{\"provider\":\"github\",\"openPullRequest\":true},\"quota\":{\"maxQueuedRequests\":1}}"
            );
            db.WorkRequests.Add(
                new WorkRequest(
                    Guid.NewGuid(),
                    rig.TenantId,
                    rig.ProjectId,
                    "Manual",
                    "Task",
                    null,
                    null,
                    null
                )
            );
            await db.SaveChangesAsync();
        }
        Assert.Equal("ProjectQuotaExceeded", (await rig.Fire(s.Id, "quota")).Reason);
        Assert.Equal(0, (await rig.Load(s.Id)).ConsecutiveFailures);
    }
}
