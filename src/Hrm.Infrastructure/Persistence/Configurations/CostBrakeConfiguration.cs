using Hrm.Domain.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CostBrakeConfiguration : IEntityTypeConfiguration<CostBrake>
{
    public void Configure(EntityTypeBuilder<CostBrake> b)
    {
        b.ToTable(
            "CostBrakes",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_CostBrakes_Values",
                    "\"Source\" IN ('schedule','chat','issue_intake') AND \"Mode\" IN ('dry_run','enforce') AND \"State\" IN ('tripped','released')"
                );
                table.HasCheckConstraint(
                    "CK_CostBrakes_Release",
                    "(\"State\" = 'tripped' AND \"ReleasedUtc\" IS NULL AND \"ReleasedBy\" IS NULL AND \"ReleaseReason\" IS NULL) OR (\"State\" = 'released' AND \"ReleasedUtc\" IS NOT NULL AND \"ReleasedBy\" IS NOT NULL AND \"ReleaseReason\" IS NOT NULL)"
                );
            }
        );
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Source).HasMaxLength(32).IsRequired();
        b.Property(x => x.Mode).HasMaxLength(16).IsRequired();
        b.Property(x => x.State).HasMaxLength(16).IsRequired();
        b.Property(x => x.Trigger).HasMaxLength(CostBrake.MaxTriggerLength).IsRequired();
        b.Property(x => x.ReleasedBy).HasMaxLength(CostBrake.MaxActorLength);
        b.Property(x => x.ReleaseReason).HasMaxLength(CostBrake.MaxReasonLength);
        // Tối đa một phanh đang tripped cho mỗi project × nguồn; các hàng đã mở lại giữ làm lịch sử.
        b.HasIndex(x => new
            {
                x.TenantId,
                x.ProjectId,
                x.Source,
            })
            .IsUnique()
            .HasFilter("\"State\" = 'tripped'");
        b.HasIndex(x => new
        {
            x.TenantId,
            x.ProjectId,
            x.TrippedUtc,
            x.Id,
        });
    }
}
