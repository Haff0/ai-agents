using Hrm.Domain.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CostAnomalyAlertConfiguration : IEntityTypeConfiguration<CostAnomalyAlert>
{
    public void Configure(EntityTypeBuilder<CostAnomalyAlert> b)
    {
        b.ToTable(
            "CostAnomalyAlerts",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_CostAnomalyAlerts_Rule",
                    "\"Rule\" IN ('source_spend','retry_loop','expensive_run','unpriced_spike','triage_share') AND \"Severity\" IN ('warning','critical')"
                );
                table.HasCheckConstraint(
                    "CK_CostAnomalyAlerts_Values",
                    "\"ObservedValue\" >= 0 AND \"BaselineValue\" >= 0 AND (\"Ratio\" IS NULL OR \"Ratio\" >= 0)"
                );
            }
        );
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Rule).HasMaxLength(32).IsRequired();
        b.Property(x => x.SubjectKey)
            .HasMaxLength(CostAnomalyAlert.MaxSubjectKeyLength)
            .IsRequired();
        b.Property(x => x.Severity).HasMaxLength(16).IsRequired();
        b.Property(x => x.Sensitivity).HasMaxLength(16).IsRequired();
        b.Property(x => x.AlgorithmVersion)
            .HasMaxLength(CostAnomalyAlert.MaxAlgorithmVersionLength)
            .IsRequired();
        b.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired();
        b.Property(x => x.State).HasMaxLength(16);
        b.Property(x => x.ExplainJson).HasMaxLength(CostAnomalyAlert.MaxExplainLength).IsRequired();
        b.Property(x => x.ObservedValue)
            .HasPrecision(CostRollup.MoneyPrecision, CostRollup.MoneyScale);
        b.Property(x => x.BaselineValue)
            .HasPrecision(CostRollup.MoneyPrecision, CostRollup.MoneyScale);
        b.Property(x => x.Ratio).HasPrecision(CostRollup.MoneyPrecision, CostRollup.MoneyScale);
        b.HasIndex(x => new
            {
                x.TenantId,
                x.ProjectId,
                x.Rule,
                x.SubjectKey,
                x.WindowStartUtc,
            })
            .IsUnique();
        b.HasIndex(x => new
        {
            x.TenantId,
            x.ProjectId,
            x.CreatedUtc,
            x.Id,
        });
    }
}
