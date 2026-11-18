using Hrm.Domain.Memory;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class ProjectMemoryNoteConfiguration : IEntityTypeConfiguration<ProjectMemoryNote>
{
    public void Configure(EntityTypeBuilder<ProjectMemoryNote> b)
    {
        b.ToTable(
            "ProjectMemoryNotes",
            t =>
            {
                t.HasCheckConstraint(
                    "CK_ProjectMemory_Status",
                    "\"Status\" IN ('pending','approved','retired')"
                );
                t.HasCheckConstraint(
                    "CK_ProjectMemory_Source",
                    "\"Source\" IN ('manual','suggested')"
                );
                t.HasCheckConstraint(
                    "CK_ProjectMemory_Approval",
                    "\"Status\" <> 'approved' OR (\"ApprovedBy\" IS NOT NULL AND \"ApprovedUtc\" IS NOT NULL)"
                );
                t.HasCheckConstraint("CK_ProjectMemory_Revision", "\"Revision\" > 0");
            }
        );
        b.HasKey(x => x.Id);
        b.Property(x => x.Text).HasMaxLength(ProjectMemoryNote.MaxTextLength).IsRequired();
        b.Property(x => x.Status).HasMaxLength(16).IsRequired();
        b.Property(x => x.Source).HasMaxLength(16).IsRequired();
        b.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        b.Property(x => x.ApprovedBy).HasMaxLength(200);
        b.Property(x => x.SourceCommit).HasMaxLength(64);
        b.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired();
        b.Property(x => x.Revision).IsConcurrencyToken();
        var fingerprintIndex = b.HasIndex(x => new
        {
            x.TenantId,
            x.ProjectId,
            x.Fingerprint,
        });
        fingerprintIndex.IsUnique();
        b.HasIndex(x => new
        {
            x.TenantId,
            x.ProjectId,
            x.Status,
            x.CreatedUtc,
        });
        b.HasOne<Project>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ProjectId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
