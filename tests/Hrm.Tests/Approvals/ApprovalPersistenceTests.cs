using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.Approvals;
using Hrm.Contracts.Common;
using Hrm.Contracts.Events;
using Hrm.Domain.Audit;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Approvals;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Approvals;

public sealed class ApprovalPersistenceTests
{
    [Fact]
    public async Task ApprovedDecisionIsDurableIdempotentAndQueuesExactlyOneResume()
    {
        await using var db = NewDb();
        var work = await SeedAsync(db);
        var outbox = new FakeOutbox();
        var service = new EfApprovalService(db, outbox, Options.Create(new ApprovalOptions()));
        await service.RequestPlanAsync(work, "human-reviewed plan", CancellationToken.None);
        Assert.Equal(WorkRequestStatus.AwaitingApproval, work.Status);

        var pending = await service.GetLatestAsync(work.Id, CancellationToken.None);
        Assert.NotNull(pending);
        Assert.Equal(ApprovalRequest.HashOf("human-reviewed plan"), pending.SnapshotHash);
        Assert.Equal(
            ApprovalOperationOutcome.Forbidden,
            (
                await service.DecideAsync(
                    work.Id,
                    pending.SnapshotHash,
                    true,
                    "creator",
                    null,
                    "c",
                    CancellationToken.None
                )
            ).Outcome
        );
        Assert.Equal(
            ApprovalOperationOutcome.Conflict,
            (
                await service.DecideAsync(
                    work.Id,
                    "stale",
                    true,
                    "reviewer",
                    null,
                    "c",
                    CancellationToken.None
                )
            ).Outcome
        );

        var result = await service.DecideAsync(
            work.Id,
            pending.SnapshotHash,
            true,
            "reviewer",
            null,
            "c",
            CancellationToken.None
        );
        Assert.Equal(ApprovalOperationOutcome.Ok, result.Outcome);
        Assert.Equal(WorkRequestStatus.Queued, work.Status);
        Assert.Equal(
            "human-reviewed plan",
            await service.GetApprovedPlanAsync(work.Id, CancellationToken.None)
        );
        Assert.Single(outbox.Messages);
        Assert.Equal(work.Id, outbox.Messages[0].WorkRequestId);

        var retry = await service.DecideAsync(
            work.Id,
            pending.SnapshotHash,
            true,
            "reviewer",
            null,
            "c",
            CancellationToken.None
        );
        Assert.Equal(ApprovalOperationOutcome.Ok, retry.Outcome);
        Assert.Single(outbox.Messages);
    }

    [Fact]
    public async Task RejectedDecisionCancelsInsteadOfQueuing()
    {
        await using var db = NewDb();
        var work = await SeedAsync(db);
        var outbox = new FakeOutbox();
        var service = new EfApprovalService(db, outbox, Options.Create(new ApprovalOptions()));
        await service.RequestPlanAsync(work, "reject this", CancellationToken.None);
        var pending = (await service.GetLatestAsync(work.Id, CancellationToken.None))!;
        var result = await service.DecideAsync(
            work.Id,
            pending.SnapshotHash,
            false,
            "reviewer",
            "unsafe",
            "c",
            CancellationToken.None
        );
        Assert.Equal(ApprovalOperationOutcome.Ok, result.Outcome);
        Assert.Equal(WorkRequestStatus.Cancelled, work.Status);
        Assert.Empty(outbox.Messages);
    }

    [Fact]
    public async Task DeadlineCancelsWaitingRequestEvenAfterServiceRecreated()
    {
        await using var db = NewDb();
        var work = await SeedAsync(db);
        var past = DateTime.UtcNow.AddDays(-2);
        var approval = ApprovalRequest.Create(
            work,
            ApprovalStage.Plan,
            "old plan",
            new[] { "required" },
            past,
            TimeSpan.FromHours(24)
        );
        work.AwaitApproval();
        db.ApprovalRequests.Add(approval);
        await db.SaveChangesAsync();

        var service = new EfApprovalService(
            db,
            new FakeOutbox(),
            Options.Create(new ApprovalOptions())
        );
        Assert.Equal(1, await service.ExpireDueAsync(CancellationToken.None));
        Assert.Equal(WorkRequestStatus.Cancelled, work.Status);
        Assert.Equal(ApprovalDecision.Expired, approval.Decision);
        Assert.Equal(0, await service.ExpireDueAsync(CancellationToken.None));
        Assert.Single(
            await db.AuditEntries.Where(a => a.Action == "approval.expired").ToListAsync()
        );
    }

    [Fact]
    public async Task OversizedPlanIsRejectedWithoutStoringPartialReview()
    {
        await using var db = NewDb();
        var work = await SeedAsync(db);
        var service = new EfApprovalService(
            db,
            new FakeOutbox(),
            Options.Create(new ApprovalOptions())
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RequestPlanAsync(work, new string('x', 20001), default)
        );
        Assert.Equal(WorkRequestStatus.Running, work.Status);
        Assert.Empty(await db.ApprovalRequests.ToListAsync());
        Assert.Empty(
            await db.AuditEntries.Where(a => a.Action == "approval.requested").ToListAsync()
        );
    }

    [Fact]
    public async Task ApprovedDiffRetainsExactPatchAndReviewEvidenceAndRejectsTampering()
    {
        await using var db = NewDb();
        var work = await SeedAsync(db);
        var service = new EfApprovalService(
            db,
            new FakeOutbox(),
            Options.Create(new ApprovalOptions())
        );
        var diff = new DiffApprovalPayload(new string('a', 40), "safe patch\n", "reviewed")
        {
            IndependentReviewPassed = true,
        };
        await service.RequestDiffAsync(work, diff, new[] { "review" }, default);
        var approval = (await service.GetLatestAsync(work.Id, default))!;
        Assert.Equal(
            ApprovalOperationOutcome.Ok,
            (
                await service.DecideAsync(
                    work.Id,
                    approval.SnapshotHash,
                    true,
                    "reviewer",
                    null,
                    "c",
                    default
                )
            ).Outcome
        );
        Assert.Equal(diff, await service.GetApprovedDiffAsync(work.Id, default));

        var stored = await db.ApprovalRequests.SingleAsync();
        db.Entry(stored).Property(a => a.Snapshot).CurrentValue = stored.Snapshot.Replace(
            "safe patch",
            "changed patch"
        );
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetApprovedDiffAsync(work.Id, default)
        );
    }

    [Fact]
    public async Task DiffContainingSecretIsRejectedInsteadOfSilentlyChangingApprovedCode()
    {
        await using var db = NewDb();
        var work = await SeedAsync(db);
        var service = new EfApprovalService(
            db,
            new FakeOutbox(),
            Options.Create(new ApprovalOptions())
        );
        var diff = new DiffApprovalPayload(
            new string('a', 40),
            "+key=sk-ABCDEFGHIJKLMNOPQRSTUV123456\n",
            "reviewed"
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RequestDiffAsync(work, diff, Array.Empty<string>(), default)
        );
        Assert.Equal(WorkRequestStatus.Running, work.Status);
        Assert.Empty(await db.ApprovalRequests.ToListAsync());
    }

    private static AppDbContext NewDb() =>
        new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );

    private static async Task<WorkRequest> SeedAsync(AppDbContext db)
    {
        var work = new WorkRequest(Guid.NewGuid(), "title", "description");
        work.MarkRunning("worker", DateTime.UtcNow.AddMinutes(10));
        db.WorkRequests.Add(work);
        db.AuditEntries.Add(
            AuditEntry.Create(
                work.TenantId,
                DateTime.UtcNow,
                AuditActorTypes.ApiKey,
                "creator",
                AuditActions.WorkRequestCreate,
                "workrequest",
                work.Id.ToString("D"),
                AuditOutcome.Success
            )
        );
        await db.SaveChangesAsync();
        return work;
    }

    private sealed class FakeOutbox : IEventOutbox
    {
        public List<WorkRequestCreatedEvent> Messages { get; } = new();

        public void Enqueue<TEvent>(TEvent e)
            where TEvent : IntegrationEvent
        {
            if (e is WorkRequestCreatedEvent msg)
                Messages.Add(msg);
        }
    }
}
