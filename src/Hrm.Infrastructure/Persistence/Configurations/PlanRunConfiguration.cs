using Hrm.Domain.Plans;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class PlanRunConfiguration : IEntityTypeConfiguration<PlanRun>
{
    public void Configure(EntityTypeBuilder<PlanRun> b)
    {
        b.ToTable("PlanRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.PlanId).HasMaxLength(PlanRun.MaxPlanIdLength).IsRequired();
        b.Property(x => x.SourceKind).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.SourceHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.SourceRef).HasMaxLength(128);
        b.Property(x => x.BaseBranch).HasMaxLength(200).IsRequired();
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(24).IsRequired();
        b.Property(x => x.ApprovedSnapshotHash).HasMaxLength(64);
        b.Property(x => x.ApprovedBy).HasMaxLength(PlanRun.MaxActorLength);
        b.Property(x => x.CreatedBy).HasMaxLength(PlanRun.MaxActorLength).IsRequired();
        b.Property(x => x.BudgetUsd).HasPrecision(18, 6);
        b.Property(x => x.CostUsd).HasPrecision(18, 6);
        b.Property(x => x.PauseReason).HasMaxLength(PlanRun.MaxReasonLength);
        b.Property(x => x.PullRequestUrl).HasMaxLength(500);
        b.Property(x => x.LeaseOwner).HasMaxLength(200);
        b.Property(x => x.ReposJson).HasMaxLength(4000);
        b.Property(x => x.PullRequestsJson).HasMaxLength(4000);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => new
        {
            x.TenantId,
            x.ProjectId,
            x.State,
        });
        b.HasIndex(x => new { x.TenantId, x.AnchorWorkRequestId }).IsUnique();
        // Chỉ một PlanRun còn sống cho mỗi (project, plan): tránh hai lần chạy giẫm nhau.
        b.HasIndex(x => new
            {
                x.TenantId,
                x.ProjectId,
                x.PlanId,
            })
            .IsUnique()
            .HasFilter("\"State\" NOT IN ('Completed','Failed','Cancelled')");
    }
}

public sealed class PlanRunDagConfiguration : IEntityTypeConfiguration<PlanRunDag>
{
    public void Configure(EntityTypeBuilder<PlanRunDag> b)
    {
        b.ToTable("PlanRunDags");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.PackagesJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.IssuesJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.EstimateJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Hash).HasMaxLength(64).IsRequired();
        b.Property(x => x.Origin).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.HasIndex(x => new { x.PlanRunId, x.Version }).IsUnique();
        b.HasOne<PlanRun>()
            .WithMany()
            .HasForeignKey(x => x.PlanRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PackageRunConfiguration : IEntityTypeConfiguration<PackageRun>
{
    public void Configure(EntityTypeBuilder<PackageRun> b)
    {
        b.ToTable("PackageRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.PackageId).HasMaxLength(PackageRun.MaxIdLength).IsRequired();
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.Tier).HasMaxLength(8);
        b.Property(x => x.Cli).HasMaxLength(64);
        b.Property(x => x.BranchName).HasMaxLength(200);
        b.Property(x => x.ResultJson).HasColumnType("jsonb");
        b.Property(x => x.ReviewOutcome).HasMaxLength(32);
        b.Property(x => x.CostUsd).HasPrecision(18, 6);
        b.HasIndex(x => new { x.PlanRunId, x.PackageId }).IsUnique();
        b.HasOne<PlanRun>()
            .WithMany()
            .HasForeignKey(x => x.PlanRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PlanRunEventConfiguration : IEntityTypeConfiguration<PlanRunEvent>
{
    public void Configure(EntityTypeBuilder<PlanRunEvent> b)
    {
        b.ToTable("PlanRunEvents");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasMaxLength(PlanRunEvent.MaxKindLength).IsRequired();
        b.Property(x => x.PackageId).HasMaxLength(PackageRun.MaxIdLength);
        b.Property(x => x.DataJson).HasColumnType("jsonb").IsRequired();
        b.HasIndex(x => new { x.PlanRunId, x.Sequence }).IsUnique();
        b.HasOne<PlanRun>()
            .WithMany()
            .HasForeignKey(x => x.PlanRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
