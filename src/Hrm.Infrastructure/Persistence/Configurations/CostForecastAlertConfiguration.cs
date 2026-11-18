using Hrm.Domain.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CostForecastAlertConfiguration : IEntityTypeConfiguration<CostForecastAlert>
{
    public void Configure(EntityTypeBuilder<CostForecastAlert> b)
    {
        ConfigureTable(b);
        ConfigureProperties(b);
        ConfigureIndexes(b);
    }

    private static void ConfigureTable(EntityTypeBuilder<CostForecastAlert> b)
    {
        b.ToTable(
            "CostForecastAlerts",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_CostForecastAlerts_Threshold",
                    "\"ThresholdPercent\" BETWEEN 1 AND 100 AND \"Scope\" IN ('Day','Month') AND \"Evidence\" IN ('LowerScenario','ExpectedScenario')"
                );
                table.HasCheckConstraint(
                    "CK_CostForecastAlerts_Money",
                    "\"LimitUsd\" > 0 AND \"ObservedKnownUsd\" >= 0 AND \"LowUsd\" >= 0 AND \"LowUsd\" <= \"ExpectedUsd\" AND \"ExpectedUsd\" <= \"HighUsd\""
                );
                table.HasCheckConstraint(
                    "CK_CostForecastAlerts_Period",
                    "\"PeriodEndUtc\" > \"PeriodStartUtc\" AND \"DataAsOfUtc\" >= \"PeriodStartUtc\" AND \"DataAsOfUtc\" <= \"PeriodEndUtc\""
                );
            }
        );
    }

    private static void ConfigureProperties(EntityTypeBuilder<CostForecastAlert> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Scope).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.ScopeKey).HasMaxLength(Budget.MaxScopeKeyLength).IsRequired();
        b.Property(x => x.Evidence).HasMaxLength(32).IsRequired();
        b.Property(x => x.AlgorithmVersion)
            .HasMaxLength(CostForecastAlert.MaxAlgorithmVersionLength)
            .IsRequired();
        b.Property(x => x.State).HasMaxLength(16);
        b.Property(x => x.Severity).HasMaxLength(16);
        b.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired();
        b.Property(x => x.ExplainJson)
            .HasMaxLength(CostForecastAlert.MaxExplainLength)
            .IsRequired();
        foreach (var money in MoneyProperties(b))
            money.HasPrecision(CostRollup.MoneyPrecision, CostRollup.MoneyScale);
    }

    private static IEnumerable<PropertyBuilder<decimal>> MoneyProperties(
        EntityTypeBuilder<CostForecastAlert> b
    )
    {
        yield return b.Property(x => x.LimitUsd);
        yield return b.Property(x => x.ObservedKnownUsd);
        yield return b.Property(x => x.LowUsd);
        yield return b.Property(x => x.ExpectedUsd);
        yield return b.Property(x => x.HighUsd);
    }

    private static void ConfigureIndexes(EntityTypeBuilder<CostForecastAlert> b)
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
