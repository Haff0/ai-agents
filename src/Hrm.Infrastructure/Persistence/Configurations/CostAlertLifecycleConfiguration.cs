using Hrm.Domain.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CostAlertLifecycleConfiguration : IEntityTypeConfiguration<CostAlertLifecycle>
{
    public void Configure(EntityTypeBuilder<CostAlertLifecycle> b)
    {
        b.ToTable(
            "CostAlertLifecycles",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_CostAlertLifecycles_State",
                    "\"Kind\" IN ('threshold','forecast','anomaly') AND \"State\" IN ('open','acknowledged','snoozed','resolved')"
                );
                table.HasCheckConstraint(
                    "CK_CostAlertLifecycles_Snooze",
                    "(\"State\" = 'snoozed' AND \"SnoozedUntilUtc\" IS NOT NULL AND \"Reason\" IS NOT NULL) OR (\"State\" <> 'snoozed' AND \"SnoozedUntilUtc\" IS NULL)"
                );
            }
        );
        // Không FK vào ba bảng cảnh báo: cảnh báo là snapshot bất biến, vòng đời đi kèm theo AlertId.
        b.HasKey(x => new { x.TenantId, x.AlertId });
        b.Property(x => x.Kind).HasMaxLength(16).IsRequired();
        b.Property(x => x.State).HasMaxLength(16).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(CostAlertLifecycle.MaxReasonLength);
        b.Property(x => x.ChangedBy).HasMaxLength(CostAlertLifecycle.MaxActorLength).IsRequired();
        b.HasIndex(x => new
        {
            x.TenantId,
            x.ProjectId,
            x.State,
        });
    }
}
