using Hrm.Domain.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class RunArtifactConfiguration : IEntityTypeConfiguration<RunArtifact>
{
    public void Configure(EntityTypeBuilder<RunArtifact> b)
    {
        b.ToTable("RunArtifacts"); b.HasKey(x => x.Id);
        b.Property(x => x.Name).HasMaxLength(64).IsRequired();
        b.Property(x => x.Sha256).HasMaxLength(64);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => new { x.TenantId, x.RunId, x.Name }).IsUnique();
        b.HasIndex(x => new { x.UpdatedUtc, x.Sealed });
        b.HasIndex(x => x.WorkRequestId);
        // No cascade FK: retention needs this cleanup index even after DB hard delete removed the run.
    }
}
