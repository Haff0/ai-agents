using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class RoutingDecisionLogConfiguration : IEntityTypeConfiguration<RoutingDecisionLog>
{
    public void Configure(EntityTypeBuilder<RoutingDecisionLog> b)
    {
        b.ToTable("RoutingDecisionLogs");
        b.HasKey(x => x.Id);
        b.Ignore(x => x.TriageParsed);
        b.Property(x => x.Tier).HasMaxLength(16).IsRequired();
        b.Property(x => x.Source).HasMaxLength(32).IsRequired();
        b.Property(x => x.Cli).HasMaxLength(64).IsRequired();
        b.Property(x => x.Model).HasMaxLength(128).IsRequired();
        b.Property(x => x.Reasons).HasMaxLength(RoutingDecisionLog.MaxReasonsLength);
        b.Property(x => x.TriageTier).HasMaxLength(16);
        b.Property(x => x.TriageRisk).HasMaxLength(16);
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(32).IsRequired();
        b.Property(x => x.FailureKind).HasMaxLength(64);
        // Dòng có trước plan 015 thuộc tenant mặc định (default cấp DB); ValueGeneratedNever: EF luôn ghi giá trị CLR.
        b.Property(x => x.TenantId)
            .IsRequired()
            .HasDefaultValue(DefaultIds.TenantId)
            .ValueGeneratedNever();
        b.HasIndex(x => x.AgentRunId).IsUnique();
        b.HasIndex(x => x.WorkRequestId);
        b.HasIndex(x => x.CreatedUtc);
        b.HasIndex(x => x.TenantId);
    }
}
