using Hrm.Domain.Chat;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hrm.Infrastructure.Persistence.Configurations;

public sealed class ChatConfiguration
    : IEntityTypeConfiguration<ChatBinding>,
        IEntityTypeConfiguration<ChatGrant>,
        IEntityTypeConfiguration<ChatConversation>,
        IEntityTypeConfiguration<ChatTurn>,
        IEntityTypeConfiguration<ChatReply>,
        IEntityTypeConfiguration<ChatTenantLease>
{
    public void Configure(EntityTypeBuilder<ChatBinding> b)
    {
        b.ToTable("ChatBindings");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.TenantId, x.Id });
        b.HasIndex(x => new
            {
                x.Channel,
                x.ConnectionId,
                x.RoomId,
            })
            .IsUnique();
        b.Property(x => x.Channel).HasMaxLength(16).HasDefaultValue("rocket");
        b.HasIndex(x => new { x.TenantId, x.NextPollUtc });
        b.Property(x => x.ConnectionId).HasMaxLength(64);
        b.Property(x => x.RoomId).HasMaxLength(128);
        b.Property(x => x.RoomKind).HasMaxLength(1);
        b.Property(x => x.LastError).HasMaxLength(80);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasOne<Project>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.ProjectId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<ChatGrant> b)
    {
        b.ToTable("ChatGrants");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.BindingId, x.RocketUserId }).IsUnique();
        b.Property(x => x.RocketUserId).HasMaxLength(128);
        b.Property(x => x.SubjectId).HasMaxLength(200);
        b.HasOne<ChatBinding>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.BindingId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<ChatConversation> b)
    {
        b.ToTable("ChatConversations");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.BindingId, x.RootId }).IsUnique();
        b.Property(x => x.RootId).HasMaxLength(128);
        b.HasOne<ChatBinding>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.BindingId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<ChatTurn> b)
    {
        b.ToTable("ChatTurns");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new
        {
            x.TenantId,
            x.BindingId,
            x.Id,
        });
        b.HasIndex(x => new { x.BindingId, x.MessageId }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.CreatedUtc });
        b.HasIndex(x => new
        {
            x.BindingId,
            x.MessageUtc,
            x.MessageId,
        });
        b.Property(x => x.MessageId).HasMaxLength(128);
        b.Property(x => x.RootId).HasMaxLength(128);
        b.Property(x => x.ActorId).HasMaxLength(128);
        b.Property(x => x.SubjectId).HasMaxLength(200);
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.Property(x => x.Model).HasMaxLength(128);
        b.Property(x => x.WorkStatus).HasMaxLength(40);
        b.Property(x => x.PromptHash).HasMaxLength(64);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.ReservedUsd).HasPrecision(18, 6);
        b.Property(x => x.CostUsd).HasPrecision(18, 6);
        b.HasOne<ChatBinding>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.BindingId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<ChatReply> b)
    {
        b.ToTable("ChatReplies");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.TurnId, x.Part }).IsUnique();
        // Channels that assign the id after sending leave RocketId empty until delivery is proven.
        b.HasIndex(x => new { x.BindingId, x.RocketId })
            .IsUnique()
            .HasFilter("\"RocketId\" <> ''");
        b.HasIndex(x => new { x.BindingId, x.NextAttemptUtc });
        b.Property(x => x.RocketId).HasMaxLength(128);
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
        b.HasOne<ChatTurn>()
            .WithMany()
            .HasForeignKey(x => new
            {
                x.TenantId,
                x.BindingId,
                x.TurnId,
            })
            .HasPrincipalKey(x => new
            {
                x.TenantId,
                x.BindingId,
                x.Id,
            })
            .OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<ChatTenantLease> b)
    {
        b.ToTable("ChatTenantLeases");
        b.HasKey(x => x.TenantId);
        b.Property(x => x.Owner).HasMaxLength(128);
        b.Property(x => x.Version).IsConcurrencyToken();
    }
}
