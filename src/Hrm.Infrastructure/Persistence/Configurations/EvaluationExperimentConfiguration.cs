using Hrm.Domain.Evaluation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class EvaluationExperimentConfiguration
    : IEntityTypeConfiguration<EvaluationExperiment>
{
    public void Configure(EntityTypeBuilder<EvaluationExperiment> b)
    {
        b.ToTable("EvaluationExperiments");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.State).HasMaxLength(20).IsRequired();
        b.Property(x => x.ReportJson).HasColumnType("jsonb").IsRequired();
        b.HasIndex(x => new { x.TenantId, x.CreatedUtc });
    }
}
