using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> b)
    {
        b.ToTable("Tenants");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(Tenant.MaxNameLength).IsRequired();

        // Tenant mặc định được seed bằng migration: dòng WorkRequests/AgentRuns có trước plan 015 nhận TenantId mặc định của cột.
        b.HasData(
            new
            {
                Id = DefaultIds.TenantId,
                Name = DefaultIds.TenantName,
                CreatedUtc = DefaultIds.SeedUtc,
            }
        );
    }
}

public sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> b)
    {
        b.ToTable("Projects");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.Name).HasMaxLength(Project.MaxNameLength).IsRequired();
        b.Property(x => x.RepoUrl).HasMaxLength(2000);
        b.Property(x => x.DefaultBranch).HasMaxLength(255).IsRequired();
        b.Property(x => x.SettingsJson).HasColumnType("jsonb");
        b.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
        // Mỗi tenant có tối đa một project mặc định.
        b.HasIndex(x => x.TenantId)
            .IsUnique()
            .HasFilter("\"IsDefault\" = TRUE")
            .HasDatabaseName("IX_Projects_TenantId_Default");

        // Project mặc định của tenant mặc định (seed bằng migration): chỗ ở của mọi WorkRequest có trước plan 015.
        b.HasData(
            new
            {
                Id = DefaultIds.ProjectId,
                TenantId = DefaultIds.TenantId,
                Name = DefaultIds.ProjectName,
                DefaultBranch = Project.FallbackBranch,
                IsDefault = true,
                CreatedUtc = DefaultIds.SeedUtc,
                UpdatedUtc = DefaultIds.SeedUtc,
            }
        );
    }
}

public sealed class ProjectMemberConfiguration : IEntityTypeConfiguration<ProjectMember>
{
    public void Configure(EntityTypeBuilder<ProjectMember> b)
    {
        b.ToTable("ProjectMembers");
        b.HasKey(x => new { x.ProjectId, x.SubjectId });
        b.Property(x => x.SubjectId).HasMaxLength(ProjectMember.MaxSubjectLength).IsRequired();
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.Role).HasConversion<string>().HasMaxLength(32).IsRequired();
        b.HasOne<Project>()
            .WithMany()
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.TenantId, x.SubjectId });
    }
}
