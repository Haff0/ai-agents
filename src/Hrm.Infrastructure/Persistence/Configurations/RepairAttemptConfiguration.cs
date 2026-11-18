using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class RepairAttemptConfiguration : IEntityTypeConfiguration<RepairAttempt>
{
    public void Configure(EntityTypeBuilder<RepairAttempt> b)
    {
        b.ToTable(
            "RepairAttempts",
            t => t.HasCheckConstraint("CK_RepairAttempts_Index", "\"Index\" BETWEEN 1 AND 10")
        );
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.ParentRunId, x.Index }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.WorkRequestId });
        b.Property(x => x.FailureSignature).HasMaxLength(64).IsRequired();
        b.Property(x => x.Summary).HasMaxLength(16000);
        b.Property(x => x.Outcome).HasMaxLength(32).IsRequired();
        b.Property(x => x.Cli).HasMaxLength(64).IsRequired();
        b.Property(x => x.Model).HasMaxLength(128).IsRequired();
        b.Property(x => x.Tier).HasMaxLength(64).IsRequired();
        b.Property(x => x.CostUsd).HasPrecision(18, 6);
        b.HasOne<AgentRun>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ParentRunId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
