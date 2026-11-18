using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Issues;
using Hrm.Domain.Tasks;
using Hrm.Tests.Retention;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Issues;

[Collection("Retention")]
public sealed class IssueRetentionTests
{
    [Fact]
    public async Task Retention_hard_delete_detaches_receipt_but_erases_report_jobs_and_source_content()
    {
        var rig = new RetentionTestRig(); var work = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        using (var db = rig.NewDb())
        {
            var entity = await db.WorkRequests.SingleAsync();
            var reference = new ExternalReference("github", "org/repo#17", "https://github.com/org/repo/issues/17", "default");
            entity.SetExternalReference(reference);
            db.ExternalIssueReceipts.Add(ExternalIssueReceipt.Create(entity.TenantId, entity.ProjectId, entity.Id, reference));
            db.IssueQueueJobs.Add(IssueQueueJob.Create(entity.TenantId, entity.ProjectId, IssueJobKind.Report, "github", "default", "report-1", "encrypted", rig.Created, entity.Id, 1));
            await db.SaveChangesAsync();
        }
        var options = new RetentionOptions { RunLogDays = 1, CompletedRequestDays = 1, HardDeleteDays = 1, BatchPauseMilliseconds = 0 };
        rig.AdvanceDays(3); await rig.NewCleaner(options).RunOnceAsync(default);
        rig.AdvanceDays(3); await rig.NewCleaner(options).RunOnceAsync(default);
        using var verify = rig.NewDb();
        Assert.Empty(await verify.WorkRequests.ToListAsync()); Assert.Empty(await verify.IssueQueueJobs.ToListAsync());
        var receipt = Assert.Single(await verify.ExternalIssueReceipts.ToListAsync()); Assert.Null(receipt.WorkRequestId);
        Assert.Equal(ExternalReference.Hash("github", "org/repo#17"), receipt.SourceHash);
    }
}
