using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CandidateRunConfiguration : IEntityTypeConfiguration<CandidateRun>
{
    public void Configure(EntityTypeBuilder<CandidateRun> b)
    {
        b.ToTable(
            "CandidateRuns",
            t => t.HasCheckConstraint("CK_CandidateRuns_Index", "\"Index\" BETWEEN 1 AND 3")
        );
        b.HasKey(c => c.Id);
        var member = b.HasIndex(c => new { c.GroupId, c.Index });
        member.IsUnique();
        b.HasIndex(c => new { c.TenantId, c.WorkRequestId });
        b.Property(c => c.PackageId).HasMaxLength(128).IsRequired();
        b.Property(c => c.Cli).HasMaxLength(64).IsRequired();
        b.Property(c => c.Model).HasMaxLength(128).IsRequired();
        b.Property(c => c.Verdict).HasMaxLength(32).IsRequired();
        b.Property(c => c.Reason).HasMaxLength(4000);
        b.Property(c => c.ScoreJson).HasColumnType("jsonb");
        b.Property(c => c.CostUsd).HasPrecision(18, 6);
        b.HasOne<WorkRequest>()
            .WithMany()
            .HasForeignKey(c => new { c.TenantId, c.WorkRequestId })
            .HasPrincipalKey(w => new { w.TenantId, w.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
