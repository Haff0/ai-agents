using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class WorkRequestConfiguration : IEntityTypeConfiguration<WorkRequest>
{
    public void Configure(EntityTypeBuilder<WorkRequest> b)
    {
        b.HasKey(x => x.Id);
        b.Ignore(x => x.Source);
        b.Property(x => x.ScheduleBudgetPerRun).HasPrecision(18, 6);
        b.Property(x => x.ScheduleBudgetPerMonth).HasPrecision(18, 6);
        b.HasIndex(x => x.ScheduleId);
        b.Ignore(x => x.ExternalRef);
        b.Property(x => x.ExternalSystem).HasMaxLength(16);
        b.Property(x => x.ExternalKey).HasMaxLength(256);
        b.Property(x => x.ExternalUrl).HasMaxLength(1024);
        b.Property(x => x.ExternalConnection).HasMaxLength(64);
        b.Property(x => x.LastIssueStateHash).HasMaxLength(64);
        b.HasIndex(x => new { x.ExternalSystem, x.ExternalKey }).IsUnique();
        b.ToTable(
            "WorkRequests",
            table =>
                table.HasCheckConstraint(
                    "CK_WorkRequests_ExternalRef",
                    "(\"ExternalSystem\" IS NULL AND \"ExternalKey\" IS NULL AND \"ExternalUrl\" IS NULL AND \"ExternalConnection\" IS NULL) OR (\"ExternalSystem\" IS NOT NULL AND \"ExternalSystem\" IN ('github','jira') AND \"ExternalKey\" IS NOT NULL AND \"ExternalUrl\" IS NOT NULL AND \"ExternalConnection\" IS NOT NULL)"
                )
        );
        b.Property(x => x.Title).HasMaxLength(500).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        b.Property(x => x.RepoUrl).HasMaxLength(2000);
        b.Property(x => x.Branch).HasMaxLength(255);
        b.Property(x => x.Mode).HasMaxLength(64);
        b.Property(x => x.PullRequestUrl).HasMaxLength(2000);
        b.Property(x => x.PullRequestState).HasMaxLength(32);
        b.Property(x => x.PullRequestNumber);
        b.Property(x => x.IdempotencyKey).HasMaxLength(128);
        b.Property(x => x.UseCodeContext); // nullable: null = theo cấu hình mặc định (plan 010)
        b.Property(x => x.LeaseOwner).HasMaxLength(128);
        // Token đồng thời lạc quan: chống hai bên (Worker/API/reaper) ghi đè nhau (plan 013).
        b.Property(x => x.Version).IsConcurrencyToken();
        // Reaper tìm request Running/Cancelling có lease hết hạn.
        b.HasIndex(x => new { x.Status, x.LeaseExpiresUtc });

        // Giá trị mặc định cấp DB = tenant/project mặc định: migration thêm cột NOT NULL cho bảng đã có dữ liệu
        // sẽ tự gán mọi dòng cũ vào project mặc định. ValueGeneratedNever: EF luôn ghi giá trị CLR, không dựa vào default.
        b.Property(x => x.TenantId)
            .IsRequired()
            .HasDefaultValue(DefaultIds.TenantId)
            .ValueGeneratedNever();
        b.Property(x => x.ProjectId)
            .IsRequired()
            .HasDefaultValue(DefaultIds.ProjectId)
            .ValueGeneratedNever();
        b.HasOne<Project>()
            .WithMany()
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => x.Status);
        b.HasIndex(x => new { x.Status, x.CreatedUtc });
        b.HasIndex(x => new { x.ProjectId, x.Status });
        b.HasIndex(x => new { x.ProjectId, x.CreatedUtc });
        // Job dọn dữ liệu (plan 018): bước 1 (đánh dấu dọn nội dung) quét theo UpdatedUtc trong số request chưa dọn;
        // bước 2 (xoá cứng) quét theo PurgedAt trong số request đã dọn. Hai index một phần, mỗi bên chỉ chứa phần liên quan.
        b.HasIndex(x => x.UpdatedUtc)
            .HasFilter("\"PurgedAt\" IS NULL")
            .HasDatabaseName("IX_WorkRequests_UpdatedUtc_Unpurged");
        b.HasIndex(x => x.PurgedAt)
            .HasFilter("\"PurgedAt\" IS NOT NULL")
            .HasDatabaseName("IX_WorkRequests_PurgedAt");
        // Idempotency-Key chỉ duy nhất trong phạm vi tenant: tenant khác dùng cùng key không đụng nhau, cũng không dò được request của nhau.
        b.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
    }
}
