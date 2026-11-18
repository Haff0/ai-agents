using Hrm.Domain.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CostPolicyConfiguration : IEntityTypeConfiguration<CostPolicy>
{
    public void Configure(EntityTypeBuilder<CostPolicy> b)
    {
        b.ToTable(
            "CostPolicies",
            table =>
                table.HasCheckConstraint(
                    "CK_CostPolicies_Thresholds",
                    "\"Thresholds\" ~ '^([1-9][0-9]?|100)(,([1-9][0-9]?|100)){0,7}$'"
                )
        );
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Thresholds).HasMaxLength(31).IsRequired();
        b.HasIndex(x => x.TenantId).IsUnique().HasFilter("\"ProjectId\" IS NULL");
        b.HasIndex(x => new { x.TenantId, x.ProjectId })
            .IsUnique()
            .HasFilter("\"ProjectId\" IS NOT NULL");
    }
}
