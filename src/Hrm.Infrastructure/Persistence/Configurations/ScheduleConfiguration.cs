using Hrm.Domain.Schedules;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class ScheduleConfiguration : IEntityTypeConfiguration<Schedule>
{
    public void Configure(EntityTypeBuilder<Schedule> b)
    {
        b.ToTable(
            "Schedules",
            t =>
                t.HasCheckConstraint(
                    "CK_Schedules_Limits",
                    "\"MaxBudgetPerRun\" > 0 AND \"MaxBudgetPerMonth\" >= \"MaxBudgetPerRun\" AND \"ConcurrencyLimit\" = 1"
                )
        );
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.CronExpression).HasMaxLength(128).IsRequired();
        b.Property(x => x.TimeZone).HasMaxLength(128).IsRequired();
        b.Property(x => x.RequestTemplate).HasMaxLength(16000).IsRequired();
        b.Property(x => x.RepoUrl).HasMaxLength(2000).IsRequired();
        b.Property(x => x.Branch).HasMaxLength(255).IsRequired();
        b.Property(x => x.MaxBudgetPerRun).HasPrecision(18, 6);
        b.Property(x => x.MaxBudgetPerMonth).HasPrecision(18, 6);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasIndex(x => new { x.Enabled, x.NextRunUtc });
        b.HasAlternateKey(x => new { x.TenantId, x.Id });
        b.HasOne<Project>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ProjectId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ScheduleRunConfiguration : IEntityTypeConfiguration<ScheduleRun>
{
    public void Configure(EntityTypeBuilder<ScheduleRun> b)
    {
        b.ToTable("ScheduleRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.TriggerKey).HasMaxLength(128).IsRequired();
        b.Property(x => x.Trigger).HasMaxLength(16).IsRequired();
        b.Property(x => x.Outcome).HasMaxLength(32).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(128);
        b.Property(x => x.BudgetCommittedUsd).HasPrecision(18, 6);
        var firing = b.HasIndex(x => new { x.ScheduleId, x.TriggerKey });
        firing.IsUnique();
        b.HasIndex(x => new { x.ScheduleId, x.CreatedUtc });
        b.HasIndex(x => new { x.ScheduleId, x.BudgetMonthUtc });
        b.HasOne<Schedule>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ScheduleId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        // Historical IDs intentionally survive WorkRequest hard retention deletion.
    }
}
