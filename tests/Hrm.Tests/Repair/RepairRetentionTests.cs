using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Tasks;
using Hrm.Tests.Retention;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Repair;

[Collection("Retention")]
public sealed class RepairRetentionTests
{
    [Fact]
    public async Task Run_retention_purges_repair_text_but_preserves_usage_then_hard_delete_removes_attempts()
    {
        var rig = new RetentionTestRig();
        var work = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        using (var db = rig.NewDb())
        {
            var parent = await db.AgentRuns.SingleAsync(r => r.WorkRequestId == work.Id);
            var attempt = RepairAttempt.Start(
                work.TenantId,
                work.Id,
                parent.Id,
                1,
                "claude",
                "model",
                "T2",
                new string('a', 64),
                "private diagnostic"
            );
            attempt.Complete(null, "Passed", 20, 0.01m, new string('b', 64), "private diagnostic");
            db.RepairAttempts.Add(attempt);
            await db.SaveChangesAsync();
        }
        rig.AdvanceDays(40);
        await rig.NewCleaner(
                new RetentionOptions
                {
                    RunLogDays = 30,
                    CompletedRequestDays = 180,
                    BatchPauseMilliseconds = 0,
                }
            )
            .RunOnceAsync(default);
        using (var db = rig.NewDb())
        {
            var attempt = await db.RepairAttempts.SingleAsync();
            Assert.Null(attempt.Summary);
            Assert.Equal(20, attempt.Tokens);
            Assert.Equal(0.01m, attempt.CostUsd);
        }
        rig.AdvanceDays(200);
        await rig.NewCleaner(
                new RetentionOptions
                {
                    RunLogDays = 30,
                    CompletedRequestDays = 180,
                    HardDeleteDays = 1,
                    BatchPauseMilliseconds = 0,
                }
            )
            .RunOnceAsync(default);
        rig.AdvanceDays(2);
        await rig.NewCleaner(
                new RetentionOptions
                {
                    RunLogDays = 30,
                    CompletedRequestDays = 180,
                    HardDeleteDays = 1,
                    BatchPauseMilliseconds = 0,
                }
            )
            .RunOnceAsync(default);
        using (var db = rig.NewDb())
        {
            Assert.Empty(await db.RepairAttempts.ToListAsync());
        }
    }
}
