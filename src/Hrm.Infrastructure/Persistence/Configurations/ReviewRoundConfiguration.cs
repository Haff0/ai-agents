using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class ReviewRoundConfiguration : IEntityTypeConfiguration<ReviewRound>
{
    public void Configure(EntityTypeBuilder<ReviewRound> b)
    {
        b.ToTable(
            "ReviewRounds",
            t => t.HasCheckConstraint("CK_ReviewRounds_Index", "\"Index\" BETWEEN 1 AND 3")
        );
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new
        {
            x.TenantId,
            x.WorkRequestId,
            x.Id,
        });
        var index = b.HasIndex(x => new { x.WorkRequestId, x.Index });
        index.IsUnique();
        var active = b.HasIndex(x => x.WorkRequestId);
        active.IsUnique().HasFilter("\"State\" <> 'Completed'");
        b.HasIndex(x => new { x.TenantId, x.WorkRequestId });
        b.HasIndex(x => x.UpdatedUtc);
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.TriggerKind).HasMaxLength(32);
        b.Property(x => x.Outcome).HasMaxLength(500);
        b.Property(x => x.HeadBranch).HasMaxLength(255);
        b.Property(x => x.BaseBranch).HasMaxLength(255);
        b.Property(x => x.HeadSha).HasMaxLength(64);
        b.Property(x => x.CommitSha).HasMaxLength(64);
        b.Property(x => x.FeedbackJson).HasColumnType("jsonb");
        b.Property(x => x.ClassificationJson).HasColumnType("jsonb");
        // Preserve the byte-exact approval artifact; jsonb would normalize its serialized hash input.
        b.Property(x => x.Snapshot).HasColumnType("text");
        b.Property(x => x.SnapshotHash).HasMaxLength(64);
        b.Property(x => x.ApprovedBy).HasMaxLength(200);
        b.Property(x => x.LeaseOwner).HasMaxLength(128);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.BudgetUsd).HasPrecision(18, 6);
        b.Property(x => x.CostUsd).HasPrecision(18, 6);
        b.HasOne<WorkRequest>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.WorkRequestId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
