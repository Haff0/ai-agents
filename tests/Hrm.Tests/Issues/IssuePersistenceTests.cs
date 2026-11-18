using Hrm.Domain.Issues;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hrm.Tests.Issues;

public sealed class IssuePersistenceTests
{
    [Fact]
    public void PostgreSQL_model_enforces_external_identity_and_receipt_delete_semantics()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused;Database=unused").Options);
        var work = db.Model.FindEntityType(typeof(WorkRequest))!;
        Assert.Contains(work.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ExternalSystem", "ExternalKey" }));
        var receipt = db.Model.FindEntityType(typeof(ExternalIssueReceipt))!;
        Assert.Contains(receipt.GetIndexes(), i => i.IsUnique && i.Properties.Single().Name == "SourceHash");
        Assert.Equal(DeleteBehavior.SetNull, receipt.GetForeignKeys().Single().DeleteBehavior);
        Assert.NotNull(receipt.GetQueryFilter()); Assert.NotNull(db.Model.FindEntityType(typeof(IssueQueueJob))!.GetQueryFilter());
        Assert.Contains(RowLevelSecuritySql.Tables, t => t.Table == "ExternalIssueReceipts");
        Assert.Contains(RowLevelSecuritySql.Tables, t => t.Table == "IssueQueueJobs");
        // Generate and translate without connecting to any database. Applying/rollback/RLS enforcement remains a live check.
        var sql = db.GetService<IMigrator>().GenerateScript("20261015073028_AddRepairAttempts", "20261015091251_AddIssueIntake", MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("ON DELETE SET NULL", sql); Assert.Contains("ENABLE ROW LEVEL SECURITY", sql);
        Assert.Contains("NULLIF(current_setting('app.tenant_id', true), '')::uuid", sql);
        Assert.Contains("\"ExternalSystem\" IS NOT NULL AND \"ExternalSystem\" IN", sql);
        Assert.Contains("CREATE UNIQUE INDEX", sql);
        var now = DateTime.UtcNow;
        var eligible = db.IssueQueueJobs.Where(j => j.Status == IssueJobStatus.Pending && j.NextAttemptUtc <= now
            && (j.Kind != IssueJobKind.Report || !db.IssueQueueJobs.Any(earlier => earlier.WorkRequestId == j.WorkRequestId
                && earlier.Sequence < j.Sequence && earlier.Status != IssueJobStatus.Completed))).Take(100).ToQueryString();
        Assert.Contains("NOT EXISTS", eligible);
    }
    [Fact]
    public void External_reference_is_immutable_and_hash_does_not_depend_on_connection_rotation()
    {
        var work = new WorkRequest(Guid.NewGuid(), "task", "d");
        var reference = new ExternalReference("github", "org/repo#17", "https://github.com/org/repo/issues/17", "default");
        work.SetExternalReference(reference); work.SetExternalReference(reference);
        Assert.Throws<InvalidOperationException>(() => work.SetExternalReference(reference with { Connection = "other" }));
        Assert.Equal(reference.SourceHash, (reference with { Connection = "other" }).SourceHash);
        Assert.NotEqual(reference.SourceHash, ExternalReference.Hash("jira", reference.Key));
    }
}
