using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class ReviewReceiptConfiguration : IEntityTypeConfiguration<ReviewReceipt>
{
    public void Configure(EntityTypeBuilder<ReviewReceipt> b)
    {
        b.HasKey(x => x.Id);
        var key = b.HasIndex(x => new { x.WorkRequestId, x.Key });
        key.IsUnique();
        b.HasIndex(x => new { x.TenantId, x.WorkRequestId });
        b.HasIndex(x => x.Delivered);
        b.Property(x => x.Key).HasMaxLength(160);
        b.Property(x => x.Kind).HasMaxLength(32);
        b.Property(x => x.Actor).HasMaxLength(100);
        b.Property(x => x.Reply).HasMaxLength(5000);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.DeliveryOwner).HasMaxLength(128);
        b.HasOne<WorkRequest>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.WorkRequestId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ReviewRound>()
            .WithMany()
            .HasForeignKey(x => new
            {
                x.TenantId,
                x.WorkRequestId,
                x.RoundId,
            })
            .HasPrincipalKey(x => new
            {
                x.TenantId,
                x.WorkRequestId,
                x.Id,
            })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
