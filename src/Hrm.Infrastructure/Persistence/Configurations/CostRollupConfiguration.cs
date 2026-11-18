using Hrm.Domain.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CostRollupConfiguration : IEntityTypeConfiguration<CostRollup>
{
    public void Configure(EntityTypeBuilder<CostRollup> b)
    {
        b.ToTable(
            "CostRollups",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_CostRollups_Counts",
                    "\"Runs\" > 0 AND \"PricedRuns\" BETWEEN 0 AND \"Runs\" AND \"InputTokenRuns\" BETWEEN 0 AND \"Runs\" AND \"OutputTokenRuns\" BETWEEN 0 AND \"Runs\" AND \"RetryClassifiedRuns\" BETWEEN 0 AND \"Runs\""
                );
                table.HasCheckConstraint(
                    "CK_CostRollups_Money",
                    "\"CostUsd\" >= 0 AND (\"PricedRuns\" > 0 OR \"CostUsd\" = 0)"
                );
                table.HasCheckConstraint(
                    "CK_CostRollups_Tokens",
                    "((\"InputTokenRuns\" = 0 AND \"InputTokens\" IS NULL) OR (\"InputTokenRuns\" > 0 AND \"InputTokens\" IS NOT NULL AND \"InputTokens\" >= 0)) AND ((\"OutputTokenRuns\" = 0 AND \"OutputTokens\" IS NULL) OR (\"OutputTokenRuns\" > 0 AND \"OutputTokens\" IS NOT NULL AND \"OutputTokens\" >= 0))"
                );
                table.HasCheckConstraint(
                    "CK_CostRollups_Retry",
                    "(\"RetryRuns\" IS NULL AND \"RetryClassifiedRuns\" < \"Runs\") OR (\"RetryRuns\" IS NOT NULL AND \"RetryClassifiedRuns\" = \"Runs\" AND \"RetryRuns\" BETWEEN 0 AND \"Runs\")"
                );
                table.HasCheckConstraint(
                    "CK_CostRollups_Bucket",
                    "(\"Granularity\" = 'hour' AND date_trunc('hour', \"BucketStartUtc\" AT TIME ZONE 'UTC') = (\"BucketStartUtc\" AT TIME ZONE 'UTC')) OR (\"Granularity\" = 'day' AND date_trunc('day', \"BucketStartUtc\" AT TIME ZONE 'UTC') = (\"BucketStartUtc\" AT TIME ZONE 'UTC'))"
                );
                table.HasCheckConstraint(
                    "CK_CostRollups_Source",
                    "\"TriggerSource\" IN ('unknown', 'api', 'chat', 'schedule', 'plan_run', 'issue_intake', 'review_round', 'repair', 'candidate', 'triage', 'planner')"
                );
            }
        );
        b.HasKey(x => new
        {
            x.TenantId,
            x.ProjectId,
            x.BucketStartUtc,
            x.Granularity,
            x.TriggerSource,
            x.Model,
            x.Tier,
            x.Cli,
        });
        b.Property(x => x.Granularity).HasMaxLength(4);
        b.Property(x => x.TriggerSource).HasMaxLength(32);
        b.Property(x => x.Model).HasMaxLength(128);
        b.Property(x => x.Tier).HasMaxLength(64);
        b.Property(x => x.Cli).HasMaxLength(64);
        b.Property(x => x.CostUsd).HasPrecision(CostRollup.MoneyPrecision, CostRollup.MoneyScale);
        b.HasIndex(x => new { x.TenantId, x.BucketStartUtc });
    }
}
