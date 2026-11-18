using Hrm.Domain.Notifications;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class NotificationSubscriptionConfiguration
    : IEntityTypeConfiguration<NotificationSubscription>
{
    public void Configure(EntityTypeBuilder<NotificationSubscription> b)
    {
        b.ToTable("NotificationSubscriptions");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.Name).HasMaxLength(NotificationSubscription.MaxNameLength);
        b.Property(x => x.UrlHost).HasMaxLength(255).IsRequired();
        // Chuỗi mã hoá (AES-GCM, base64) dài hơn URL gốc ~4/3 lần.
        b.Property(x => x.UrlProtected).HasMaxLength(4096).IsRequired();
        b.Property(x => x.SecretProtected).HasMaxLength(1024);
        b.Property(x => x.EventTypes).HasMaxLength(512).IsRequired();
        b.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();

        b.HasOne<Project>()
            .WithMany()
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
        // Đếm số subscription mỗi API key và liệt kê theo project.
        b.HasIndex(x => new { x.TenantId, x.CreatedBy });
        b.HasIndex(x => new { x.TenantId, x.ProjectId });
    }
}

public sealed class NotificationDeliveryConfiguration
    : IEntityTypeConfiguration<NotificationDelivery>
{
    public void Configure(EntityTypeBuilder<NotificationDelivery> b)
    {
        b.ToTable("NotificationDeliveries");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TenantId).IsRequired();
        b.Property(x => x.EventType).HasMaxLength(64).IsRequired();
        b.Property(x => x.Payload).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.LastError).HasMaxLength(NotificationDelivery.MaxErrorLength);
        // Nhận việc bằng cập nhật có điều kiện: hai dispatcher cùng claim một hàng thì chỉ một bên thành công (plan 020).
        b.Property(x => x.Version).IsConcurrencyToken();

        b.HasOne<NotificationSubscription>()
            .WithMany()
            .HasForeignKey(x => x.SubscriptionId)
            .OnDelete(DeleteBehavior.Cascade);

        // Truy vấn nóng của dispatcher: còn chờ gửi và đã tới hạn.
        b.HasIndex(x => new { x.Status, x.NextAttemptUtc });
        // Mỗi (sự kiện, subscription) đúng một hàng: chống phát hai lần cùng một sự kiện cho một subscription.
        b.HasIndex(x => new { x.EventId, x.SubscriptionId }).IsUnique();
        b.HasIndex(x => new { x.SubscriptionId, x.CreatedUtc });
        // Dọn hàng cũ.
        b.HasIndex(x => x.CompletedUtc);
    }
}
