using Hrm.Infrastructure.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> b)
    {
        b.ToTable("OutboxMessages");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasMaxLength(200).IsRequired();
        b.Property(x => x.RoutingKey).HasMaxLength(200).IsRequired();
        b.Property(x => x.Payload).IsRequired();
        b.Property(x => x.CorrelationId).HasMaxLength(200);
        b.Property(x => x.LastError).HasMaxLength(2000);
        // Truy vấn nóng của dispatcher: chưa gửi và đã tới hạn.
        b.HasIndex(x => new { x.ProcessedUtc, x.NextAttemptUtc });
        b.HasIndex(x => x.CreatedUtc);
    }
}
