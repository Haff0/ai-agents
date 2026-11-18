using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class AgentRunConfiguration : IEntityTypeConfiguration<AgentRun>
{
    public void Configure(EntityTypeBuilder<AgentRun> b)
    {
        b.ToTable(
            "AgentRuns",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_AgentRuns_PromptTemplate",
                    "(\"PromptTemplateId\" IS NULL AND \"PromptTemplateVersion\" IS NULL) OR (\"PromptTemplateId\" IS NOT NULL AND \"PromptTemplateVersion\" IS NOT NULL AND \"PromptTemplateVersion\" > 0)"
                );
                table.HasCheckConstraint(
                    "CK_AgentRuns_TriggerSource",
                    "\"TriggerSource\" IS NULL OR \"TriggerSource\" IN ('unknown', 'api', 'chat', 'schedule', 'plan_run', 'issue_intake', 'review_round', 'repair', 'candidate', 'triage', 'planner')"
                );
            }
        );
        b.HasKey(x => x.Id);
        b.Property(x => x.PackageId).HasMaxLength(128);
        b.Property(x => x.RepoAlias).HasMaxLength(32);
        b.HasIndex(x => x.CandidateRunId);
        b.HasIndex(x => x.ReviewRoundId);
        b.HasOne<ReviewRound>()
            .WithMany()
            .HasForeignKey(x => new
            {
                x.TenantId,
                x.WorkRequestId,
                x.ReviewRoundId,
            })
            .HasPrincipalKey(x => new
            {
                x.TenantId,
                x.WorkRequestId,
                x.Id,
            })
            .OnDelete(DeleteBehavior.Cascade);
        b.Property(x => x.RunKind).HasMaxLength(32);
        b.Property(x => x.TriggerSource).HasMaxLength(RunTriggerSources.MaximumLength);
        b.Property(x => x.Cli).HasMaxLength(64).IsRequired();
        b.Property(x => x.Model).HasMaxLength(128).IsRequired();
        b.Property(x => x.Tier).HasMaxLength(64).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        b.Property(x => x.RoutingSource).HasMaxLength(64);
        b.Property(x => x.PromptTemplateId).HasMaxLength(129);
        b.Property(x => x.FailureKind).HasMaxLength(32);
        b.Property(x => x.ErrorMessage).HasMaxLength(4000);
        b.Property(x => x.RepairSummaryJson).HasColumnType("jsonb");
        b.Property(x => x.PolicyViolationsJson).HasColumnType("jsonb");
        // Usage & chi phí (plan 007). Cột nullable: dòng cũ và run chưa biết chi phí đều hợp lệ.
        b.Property(x => x.PlanId).HasMaxLength(128);
        b.Property(x => x.CostUsd).HasPrecision(18, 6);
        b.Property(x => x.UsageSource).HasMaxLength(16);
        b.Property(x => x.CostNote).HasMaxLength(Hrm.Domain.Tasks.AgentRun.MaxCostNoteLength);
        b.HasIndex(x => x.StartedUtc);
        b.HasIndex(x => x.PlanId);
        b.Property(x => x.TenantId)
            .IsRequired()
            .HasDefaultValue(DefaultIds.TenantId)
            .ValueGeneratedNever();
        b.HasIndex(x => x.WorkRequestId);
        b.HasIndex(x => x.TenantId);
        // Job dọn dữ liệu (plan 018) tìm run đã kết thúc, chưa dọn nội dung, quá hạn: index một phần giữ nhỏ khi phần lớn đã dọn.
        b.HasIndex(x => x.EndedUtc)
            .HasFilter("\"PurgedAt\" IS NULL")
            .HasDatabaseName("IX_AgentRuns_EndedUtc_Unpurged");
    }
}
