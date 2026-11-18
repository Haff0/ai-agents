using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Tasks;

/// <summary>Durable per-comment/check identity and response outbox; source text is stored once on its round.</summary>
public sealed class ReviewReceipt : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid WorkRequestId { get; private set; }
    public Guid? RoundId { get; private set; }
    public string Key { get; private set; } = "";
    public string Kind { get; private set; } = "";
    public long ExternalId { get; private set; }
    public long? ReplyTo { get; private set; }
    public string Actor { get; private set; } = "";
    public string? Reply { get; private set; }
    public bool Delivered { get; private set; }
    public string? DeliveryOwner { get; private set; }
    public DateTime? DeliveryLeaseUtc { get; private set; }
    public Guid Version { get; private set; } = Guid.NewGuid();

    public bool ClaimDelivery(string owner, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(owner) || owner.Length > 128)
            throw new ArgumentException("Invalid delivery lease owner.");
        if (Delivered || Reply is null || DeliveryLeaseUtc > now && DeliveryOwner != owner)
            return false;
        DeliveryOwner = owner;
        DeliveryLeaseUtc = now.AddMinutes(5);
        Version = Guid.NewGuid();
        return true;
    }

    public DateTime CreatedUtc { get; private set; }

    private ReviewReceipt() { }

    public static ReviewReceipt Create(
        Guid tenant,
        Guid work,
        Guid? round,
        string key,
        string kind,
        long id,
        long? replyTo,
        string actor,
        DateTime now
    )
    {
        if (
            tenant == Guid.Empty
            || work == Guid.Empty
            || key.Length is < 1 or > 160
            || id < 1
            || kind is not ("inline" or "comment" or "review" or "check")
            || actor.Length > 100
        )
            throw new ArgumentException("Invalid review receipt identity.");
        return new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenant,
            WorkRequestId = work,
            RoundId = round,
            Key = key,
            Kind = kind,
            ExternalId = id,
            ReplyTo = replyTo,
            Actor = actor,
            CreatedUtc = now,
        };
    }

    public void Respond(string? reply)
    {
        if (reply?.Length > 5000)
            throw new ArgumentException("Review response exceeds limits.");
        Reply = reply;
        Version = Guid.NewGuid();
        if (reply is null)
            Delivered = true;
    }

    public void MarkDelivered()
    {
        Delivered = true;
        DeliveryOwner = null;
        DeliveryLeaseUtc = null;
        Version = Guid.NewGuid();
    }

    public void PurgeReply()
    {
        if (Delivered)
            Reply = null;
    }
}
