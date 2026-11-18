using Hrm.Domain.Preview;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class PlanPreviewConfiguration : IEntityTypeConfiguration<PlanPreview>
{
    public void Configure(EntityTypeBuilder<PlanPreview> b)
    {
        b.ToTable(
            "PlanPreviews",
            t =>
                t.HasCheckConstraint(
                    "CK_PlanPreviews_Cost",
                    "\"EstimatedCostMin\" >= 0 AND \"EstimatedCostMax\" >= \"EstimatedCostMin\""
                )
        );
        b.HasKey(x => x.Id);
        b.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        b.Property(x => x.RequestHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.PayloadJson).HasColumnType("jsonb");
        b.Property(x => x.EstimatedCostMin).HasPrecision(18, 6);
        b.Property(x => x.EstimatedCostMax).HasPrecision(18, 6);
        b.Property(x => x.PlanningCostUsd).HasPrecision(18, 6);
        b.HasIndex(x => new
        {
            x.TenantId,
            x.ProjectId,
            x.CreatedBy,
            x.RequestHash,
            x.ExpiresUtc,
        });
        b.HasOne<Project>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ProjectId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
