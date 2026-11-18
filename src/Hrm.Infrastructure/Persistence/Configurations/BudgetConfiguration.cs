using Hrm.Domain.Cost;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class BudgetConfiguration : IEntityTypeConfiguration<Budget>
{
    public void Configure(EntityTypeBuilder<Budget> b)
    {
        b.ToTable("Budgets");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TenantId)
            .IsRequired()
            .HasDefaultValue(DefaultIds.TenantId)
            .ValueGeneratedNever();
        b.Property(x => x.ProjectId).IsRequired().ValueGeneratedNever();
        b.Property(x => x.Scope).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.ScopeKey).HasMaxLength(Budget.MaxScopeKeyLength).IsRequired();
        b.Property(x => x.LimitUsd).HasPrecision(18, 6);
        b.Property(x => x.SpentUsd).HasPrecision(18, 6);
        b.Property(x => x.ReservedUsd).HasPrecision(18, 6);
        b.Property(x => x.ApprovedBy).HasMaxLength(Budget.MaxApprovedByLength);
        b.Property(x => x.ApprovalReason).HasMaxLength(Budget.MaxReasonLength);
        // Token đồng thời lạc quan: hai Worker cùng đặt chỗ thì một bên đọc lại (không có "lọt" qua trần do kiểm tra rồi ghi lệch nhau).
        b.Property(x => x.Version).IsConcurrencyToken();

        // Mỗi (tenant, project, phạm vi, khoá) đúng một bộ đếm.
        b.HasIndex(x => new
        {
            x.TenantId,
            x.ProjectId,
            x.Scope,
            x.ScopeKey,
        })
            .IsUnique();
    }
}
