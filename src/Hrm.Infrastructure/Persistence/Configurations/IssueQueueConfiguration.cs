using Hrm.Domain.Issues;
using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class IssueQueueConfiguration : IEntityTypeConfiguration<IssueQueueJob>
{
    public void Configure(EntityTypeBuilder<IssueQueueJob> b)
    {
        b.ToTable("IssueQueueJobs"); b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.System).HasMaxLength(16); b.Property(x => x.Connection).HasMaxLength(64);
        b.Property(x => x.DedupeKey).HasMaxLength(256); b.Property(x => x.LastError).HasMaxLength(64);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => new { x.Kind, x.System, x.Connection, x.DedupeKey }).IsUnique();
        b.HasIndex(x => new { x.Status, x.NextAttemptUtc });
        b.HasIndex(x => new { x.WorkRequestId, x.Sequence });
        b.HasIndex(x => x.TenantId);
        b.HasOne<WorkRequest>().WithMany().HasForeignKey(x => x.WorkRequestId).OnDelete(DeleteBehavior.Cascade);
    }
}
public sealed class ExternalIssueReceiptConfiguration : IEntityTypeConfiguration<ExternalIssueReceipt>
{
    public void Configure(EntityTypeBuilder<ExternalIssueReceipt> b)
    {
        b.ToTable("ExternalIssueReceipts"); b.HasKey(x => x.Id);
        b.Property(x => x.SourceHash).HasMaxLength(64); b.HasIndex(x => x.SourceHash).IsUnique();
        b.HasIndex(x => x.TenantId);
        b.HasOne<WorkRequest>().WithMany().HasForeignKey(x => x.WorkRequestId).OnDelete(DeleteBehavior.SetNull);
    }
}
