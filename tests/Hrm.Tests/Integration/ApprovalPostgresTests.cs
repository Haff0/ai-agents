using Hrm.Application.Features.Approvals;
using Hrm.Domain.Audit;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Approvals;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Integration;

public sealed class ApprovalPostgresTests
{
    private static EfApprovalService Service(AppDbContext db) =>
        new(db, new EfEventOutbox(db), Options.Create(new ApprovalOptions()));

    [IntegrationFact(PostgresTestDatabase.Env)]
    public Task ApprovalSurvivesNewContexts_WithAtomicAuditAndOneResume() =>
        VerifyDecisionAsync(true);

    [IntegrationFact(PostgresTestDatabase.Env)]
    public Task RejectionSurvivesNewContexts_WithAtomicAuditAndNoResume() =>
        VerifyDecisionAsync(false);

    [IntegrationFact(PostgresTestDatabase.Env)]
    public async Task ConcurrentDecisionRollsBackLosingAuditAndOutbox()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var id = Guid.NewGuid();
        string hash;
        await using (var db = pg.NewContext())
        {
            var work = new WorkRequest(id, "concurrent review", "description");
            work.MarkRunning();
            db.WorkRequests.Add(work);
            db.AuditEntries.Add(
                AuditEntry.Create(
                    work.TenantId,
                    DateTime.UtcNow,
                    AuditActorTypes.ApiKey,
                    "creator",
                    "workrequest.create",
                    "workrequest",
                    id.ToString("D"),
                    AuditOutcome.Success
                )
            );
            await db.SaveChangesAsync();
            await Service(db).RequestPlanAsync(work, "plan", default);
            hash = (await Service(db).GetLatestAsync(id, default))!.SnapshotHash;
        }
        await using var first = pg.NewContext();
        await using var second = pg.NewContext();
        // Both callers read the same pending Version before either can save a decision.
        await first.ApprovalRequests.LoadAsync();
        await first.WorkRequests.LoadAsync();
        await second.ApprovalRequests.LoadAsync();
        await second.WorkRequests.LoadAsync();
        Assert.Equal(
            ApprovalOperationOutcome.Ok,
            (
                await Service(first).DecideAsync(id, hash, true, "reviewer-one", null, "c", default)
            ).Outcome
        );
        Assert.Equal(
            ApprovalOperationOutcome.Conflict,
            (
                await Service(second)
                    .DecideAsync(id, hash, true, "reviewer-two", null, "c", default)
            ).Outcome
        );
        await using var verify = pg.NewContext();
        Assert.Equal(1, await verify.Set<OutboxMessage>().CountAsync());
        var audit = await verify.AuditEntries.SingleAsync(a => a.Action == "approval.approved");
        Assert.Equal("reviewer-one", audit.ActorId);
    }

    [IntegrationFact(PostgresTestDatabase.Env)]
    public async Task ExpiryAfterNewContextCancelsRequestAndPersistsExactlyOneAudit()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var id = Guid.NewGuid();
        await using (var db = pg.NewContext())
        {
            var work = new WorkRequest(id, "expired review", "description");
            work.MarkRunning();
            var approval = ApprovalRequest.Create(
                work,
                ApprovalStage.Plan,
                "old plan",
                new[] { "review" },
                DateTime.UtcNow.AddDays(-2),
                TimeSpan.FromHours(24)
            );
            work.AwaitApproval();
            db.WorkRequests.Add(work);
            db.ApprovalRequests.Add(approval);
            await db.SaveChangesAsync();
        }
        await using (var db = pg.NewContext())
        {
            Assert.Equal(1, await Service(db).ExpireDueAsync(default));
            Assert.Equal(0, await Service(db).ExpireDueAsync(default));
        }
        await using var verify = pg.NewContext();
        Assert.Equal(WorkRequestStatus.Cancelled, (await verify.WorkRequests.SingleAsync()).Status);
        Assert.Equal(
            ApprovalDecision.Expired,
            (await verify.ApprovalRequests.SingleAsync()).Decision
        );
        Assert.Equal(1, await verify.AuditEntries.CountAsync(a => a.Action == "approval.expired"));
        Assert.Empty(await verify.Set<OutboxMessage>().ToListAsync());
    }

    private static async Task VerifyDecisionAsync(bool approve)
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var id = Guid.NewGuid();
        string hash;
        await using (var db = pg.NewContext())
        {
            var work = new WorkRequest(id, "review", "description");
            work.MarkRunning();
            db.WorkRequests.Add(work);
            db.AuditEntries.Add(
                AuditEntry.Create(
                    work.TenantId,
                    DateTime.UtcNow,
                    AuditActorTypes.ApiKey,
                    "creator",
                    "workrequest.create",
                    "workrequest",
                    id.ToString("D"),
                    AuditOutcome.Success
                )
            );
            await db.SaveChangesAsync();
            await Service(db).RequestPlanAsync(work, "persisted plan", default);
            hash = (await Service(db).GetLatestAsync(id, default))!.SnapshotHash;
        }

        // A new context/service has no state from the original Worker.
        await using (var db = pg.NewContext())
        {
            var service = Service(db);
            Assert.Equal("persisted plan", (await service.GetLatestAsync(id, default))!.Snapshot);
            Assert.Equal(
                ApprovalOperationOutcome.Conflict,
                (
                    await service.DecideAsync(
                        id,
                        new string('0', 64),
                        approve,
                        "reviewer",
                        null,
                        "test",
                        default
                    )
                ).Outcome
            );
            Assert.Equal(
                ApprovalOperationOutcome.Ok,
                (
                    await service.DecideAsync(
                        id,
                        hash,
                        approve,
                        "reviewer",
                        "review complete",
                        "test",
                        default
                    )
                ).Outcome
            );
        }
        await using (var db = pg.NewContext())
        {
            var service = Service(db);
            Assert.Equal(
                ApprovalOperationOutcome.Ok,
                (
                    await service.DecideAsync(id, hash, approve, "reviewer", null, "test", default)
                ).Outcome
            );
            var work = await db.WorkRequests.SingleAsync(w => w.Id == id);
            Assert.Equal(
                approve ? WorkRequestStatus.Queued : WorkRequestStatus.Cancelled,
                work.Status
            );
            Assert.Equal(approve ? 1 : 0, await db.Set<OutboxMessage>().CountAsync());
            Assert.Equal(
                1,
                await db.AuditEntries.CountAsync(a =>
                    a.TargetId == id.ToString("D")
                    && a.Action == (approve ? "approval.approved" : "approval.rejected")
                )
            );
        }
    }
}
