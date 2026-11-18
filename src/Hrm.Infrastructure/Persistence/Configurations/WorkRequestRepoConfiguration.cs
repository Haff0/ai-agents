using Hrm.Domain.Repositories;
using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class WorkRequestRepoConfiguration : IEntityTypeConfiguration<WorkRequestRepo>
{
    public void Configure(EntityTypeBuilder<WorkRequestRepo> b)
    {
        b.HasKey(r => r.Id);
        var alias = b.HasIndex(r => new { r.WorkRequestId, r.Alias });
        alias.IsUnique();
        b.Property(r => r.Alias).HasMaxLength(32);
        b.Property(r => r.RepoUrl).HasMaxLength(2000);
        b.Property(r => r.BaseBranch).HasMaxLength(255);
        b.Property(r => r.Role).HasMaxLength(16);
        b.Property(r => r.State).HasMaxLength(32);
        b.Property(r => r.BaseCommit).HasMaxLength(64);
        b.Property(r => r.CommitSha).HasMaxLength(64);
        b.Property(r => r.Context).HasMaxLength(12000);
        b.Property(r => r.Snapshot).HasColumnType("text");
        b.Property(r => r.ValidationCommandsJson).HasColumnType("jsonb");
        b.Property(r => r.DependsOnJson).HasColumnType("jsonb");
        b.Property(r => r.Outcome).HasMaxLength(500);
        b.Property(r => r.PullRequestUrl).HasMaxLength(2000);
        b.Property(r => r.PullRequestState).HasMaxLength(32);
        b.Property(r => r.Version).IsConcurrencyToken();
        b.HasOne<WorkRequest>()
            .WithMany()
            .HasForeignKey(r => new { r.TenantId, r.WorkRequestId })
            .HasPrincipalKey(w => new { w.TenantId, w.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
