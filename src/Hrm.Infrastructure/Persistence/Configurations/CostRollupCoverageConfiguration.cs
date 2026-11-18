using Hrm.Domain.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CostRollupCoverageConfiguration : IEntityTypeConfiguration<CostRollupCoverage>
{
    public void Configure(EntityTypeBuilder<CostRollupCoverage> b)
    {
        b.ToTable(
            "CostRollupCoverages",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_CostRollupCoverages_Day",
                    "date_trunc('day', \"DayUtc\" AT TIME ZONE 'UTC') = (\"DayUtc\" AT TIME ZONE 'UTC')"
                );
                table.HasCheckConstraint(
                    "CK_CostRollupCoverages_Window",
                    "\"ReadThroughUtc\" >= \"DayUtc\" AND \"ReadThroughUtc\" <= \"DayUtc\" + INTERVAL '24 hours' AND \"CompletedUtc\" >= \"ReadThroughUtc\""
                );
                table.HasCheckConstraint(
                    "CK_CostRollupCoverages_Counts",
                    "\"SourceRuns\" >= 0 AND \"PricedRuns\" BETWEEN 0 AND \"SourceRuns\" AND \"SchemaVersion\" = 1"
                );
            }
        );
        // Không FK vào AgentRun/Tenant: marker là chứng nhận của job, dọn theo retention riêng.
        b.HasKey(x => new { x.TenantId, x.DayUtc });
        b.Ignore(x => x.IsDayClosed);
        b.HasIndex(x => new { x.TenantId, x.CompletedUtc });
    }
}
