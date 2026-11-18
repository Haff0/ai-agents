using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class ApprovalRequestConfiguration : IEntityTypeConfiguration<ApprovalRequest>
{
    public void Configure(EntityTypeBuilder<ApprovalRequest> b)
    {
        b.ToTable("ApprovalRequests");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TenantId).IsRequired().ValueGeneratedNever();
        b.Property(x => x.ProjectId).IsRequired().ValueGeneratedNever();
        b.Property(x => x.Stage).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.Decision).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.Snapshot).IsRequired();
        b.Property(x => x.SnapshotHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.Reasons).HasMaxLength(2000).IsRequired();
        b.Property(x => x.DecidedBy).HasMaxLength(200);
        b.Property(x => x.DecisionReason).HasMaxLength(1000);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasOne<WorkRequest>()
            .WithMany()
            .HasForeignKey(x => x.WorkRequestId)
            .OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new
        {
            x.WorkRequestId,
            x.Stage,
            x.SnapshotHash,
        });
        b.HasIndex(x => new { x.Decision, x.ExpiresUtc });
    }
}
