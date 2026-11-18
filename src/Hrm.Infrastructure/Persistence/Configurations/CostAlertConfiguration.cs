using Hrm.Domain.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CostAlertConfiguration : IEntityTypeConfiguration<CostAlert>
{
    public void Configure(EntityTypeBuilder<CostAlert> b)
    {
        ConfigureTable(b);
        ConfigureProperties(b);
        ConfigureIndexes(b);
    }

    private static void ConfigureTable(EntityTypeBuilder<CostAlert> b)
    {
        b.ToTable(
            "CostAlerts",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_CostAlerts_Threshold",
                    "\"ThresholdPercent\" BETWEEN 1 AND 100 AND \"Kind\" = 'threshold'"
                );
                table.HasCheckConstraint(
                    "CK_CostAlerts_Money",
                    "\"LimitUsd\" > 0 AND \"SpentUsd\" >= 0 AND \"ObservedReservedUsd\" >= 0 AND \"ActiveReservedUsd\" BETWEEN 0 AND \"ObservedReservedUsd\""
                );
                table.HasCheckConstraint(
                    "CK_CostAlerts_Period",
                    "(\"Scope\" = 'Plan' AND \"PeriodStartUtc\" IS NULL AND \"PeriodEndUtc\" IS NULL) OR (\"Scope\" IN ('Day','Month','ScheduleMonth') AND \"PeriodStartUtc\" IS NOT NULL AND \"PeriodEndUtc\" IS NOT NULL AND \"PeriodEndUtc\" > \"PeriodStartUtc\")"
                );
            }
        );
    }

    private static void ConfigureProperties(EntityTypeBuilder<CostAlert> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Scope).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.ScopeKey).HasMaxLength(Budget.MaxScopeKeyLength).IsRequired();
        b.Property(x => x.Kind).HasMaxLength(16);
        b.Property(x => x.State).HasMaxLength(16);
        b.Property(x => x.Severity).HasMaxLength(16);
        b.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired();
        b.Property(x => x.ExplainJson).HasMaxLength(2000).IsRequired();
        b.Property(x => x.LimitUsd).HasPrecision(28, 6);
        b.Property(x => x.SpentUsd).HasPrecision(28, 6);
        b.Property(x => x.ObservedReservedUsd).HasPrecision(28, 6);
        b.Property(x => x.ActiveReservedUsd).HasPrecision(28, 6);
    }

    private static void ConfigureIndexes(EntityTypeBuilder<CostAlert> b)
    {
        b.HasIndex(x => new
            {
                x.TenantId,
                x.ProjectId,
                x.Scope,
                x.ScopeKey,
                x.ThresholdPercent,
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
