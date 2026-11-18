using Hrm.Domain.Audit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> b)
    {
        b.ToTable("AuditEntries");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();

        // Số thứ tự do DB cấp (identity): thứ tự thật của nhật ký chỉ-thêm, và là con trỏ phân trang của GET /api/audit.
        b.Property(x => x.Sequence).ValueGeneratedOnAdd();

        // Guid.Empty = chưa xác định tenant (request chưa xác thực), nên không có khoá ngoại tới Tenants.
        b.Property(x => x.TenantId).IsRequired().ValueGeneratedNever();
        b.Property(x => x.ActorType).HasMaxLength(AuditEntry.MaxActorTypeLength).IsRequired();
        b.Property(x => x.ActorId).HasMaxLength(AuditEntry.MaxActorIdLength).IsRequired();
        b.Property(x => x.Action).HasMaxLength(AuditEntry.MaxActionLength).IsRequired();
        b.Property(x => x.TargetType).HasMaxLength(AuditEntry.MaxTargetTypeLength).IsRequired();
        b.Property(x => x.TargetId).HasMaxLength(AuditEntry.MaxTargetIdLength);
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.CorrelationId).HasMaxLength(AuditEntry.MaxCorrelationIdLength);
        b.Property(x => x.MetadataJson).HasMaxLength(AuditEntry.MaxMetadataLength);

        // Duyệt theo thời gian (có/không lọc tenant), theo chủ thể và theo đối tượng.
        b.HasIndex(x => x.OccurredUtc);
        b.HasIndex(x => new { x.ActorId, x.OccurredUtc });
        b.HasIndex(x => new { x.TargetType, x.TargetId });
        b.HasIndex(x => new { x.TenantId, x.Sequence });
    }
}
