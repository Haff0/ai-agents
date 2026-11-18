using Hrm.Domain.Indexing;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class CodeIndexJobConfiguration : IEntityTypeConfiguration<CodeIndexJob>
{
    public void Configure(EntityTypeBuilder<CodeIndexJob> b)
    {
        b.ToTable("CodeIndexJobs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ProjectId).IsRequired();
        b.Property(x => x.RepoUrl).HasMaxLength(2000).IsRequired();
        b.Property(x => x.RepoKey).HasMaxLength(64).IsRequired();
        b.Property(x => x.Branch).HasMaxLength(255).IsRequired();
        b.Property(x => x.Collection).HasMaxLength(200).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        b.Property(x => x.FromCommit).HasMaxLength(64);
        b.Property(x => x.ToCommit).HasMaxLength(64);
        b.Property(x => x.Error).HasMaxLength(CodeIndexJob.MaxErrorLength);
        b.Ignore(x => x.IsActive);

        b.HasIndex(x => new { x.ProjectId, x.CreatedUtc });
        b.HasIndex(x => new
        {
            x.ProjectId,
            x.RepoKey,
            x.Branch,
            x.Status,
        });
        b.HasIndex(x => x.TenantId);
    }
}

public sealed class CodeIndexStateConfiguration : IEntityTypeConfiguration<CodeIndexState>
{
    public void Configure(EntityTypeBuilder<CodeIndexState> b)
    {
        b.ToTable("CodeIndexStates");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.ProjectId).IsRequired();
        b.Property(x => x.RepoUrl).HasMaxLength(2000).IsRequired();
        b.Property(x => x.RepoKey).HasMaxLength(64).IsRequired();
        b.Property(x => x.Branch).HasMaxLength(255).IsRequired();
        b.Property(x => x.Collection).HasMaxLength(200).IsRequired();
        b.Property(x => x.LastIndexedCommit).HasMaxLength(64).IsRequired();

        // Mỗi project có đúng một trạng thái cho một repo+nhánh.
        b.HasIndex(x => new
        {
            x.ProjectId,
            x.RepoKey,
            x.Branch,
        })
            .IsUnique();
        b.HasIndex(x => x.TenantId);
    }
}
