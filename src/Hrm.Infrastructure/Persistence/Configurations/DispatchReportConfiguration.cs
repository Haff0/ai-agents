using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class DispatchReportConfiguration : IEntityTypeConfiguration<DispatchReportRecord>
{
    public void Configure(EntityTypeBuilder<DispatchReportRecord> b)
    {
        b.ToTable("DispatchReports");
        b.HasKey(r => r.Id);
        b.HasIndex(r => new { r.TenantId, r.WorkRequestId }).IsUnique();
        b.Property(r => r.PlanId).HasMaxLength(DispatchReportRecord.MaxPlanIdLength).IsRequired();
        b.Property(r => r.Status).HasMaxLength(DispatchReportRecord.MaxStatusLength).IsRequired();
        b.Property(r => r.ReportJson).HasColumnType("jsonb").IsRequired();
        b.HasOne<WorkRequest>()
            .WithMany()
            .HasForeignKey(r => new { r.TenantId, r.WorkRequestId })
            .HasPrincipalKey(w => new { w.TenantId, w.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
