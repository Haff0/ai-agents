using Hrm.Domain.Laya;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class LayaShadowLogConfiguration : IEntityTypeConfiguration<LayaShadowLog>
{
    public void Configure(EntityTypeBuilder<LayaShadowLog> b)
    {
        b.ToTable("LayaShadowLogs");
        b.HasKey(x => x.Id);
        b.Property(x => x.InputHash).HasMaxLength(LayaShadowLog.HashLength).IsRequired();
        b.Property(x => x.InputTitle).HasMaxLength(LayaShadowLog.MaxTitleLength).IsRequired();
        b.Property(x => x.InputDescription)
            .HasMaxLength(LayaShadowLog.MaxDescriptionLength)
            .IsRequired();
        b.Property(x => x.LayaTier).HasMaxLength(16);
        b.Property(x => x.LayaRisk).HasMaxLength(16);
        b.Property(x => x.ModelVersion).HasMaxLength(LayaShadowLog.MaxVersionLength).IsRequired();
        b.Property(x => x.LlmTier).HasMaxLength(16).IsRequired();
        b.Property(x => x.TenantId)
            .IsRequired()
            .HasDefaultValue(DefaultIds.TenantId)
            .ValueGeneratedNever();
        b.HasIndex(x => x.InputHash);
        b.HasIndex(x => x.CreatedUtc);
        b.HasIndex(x => x.TenantId);
    }
}
