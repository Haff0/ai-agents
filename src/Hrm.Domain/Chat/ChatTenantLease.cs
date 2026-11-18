using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Chat;

/// <summary>Tenant-wide serialization fences inbox/checkpoint, turn ordering and quota reservations across Workers.</summary>
public sealed class ChatTenantLease : ITenantScoped
{
    public Guid TenantId { get; set; }
    public string? Owner { get; set; }
    public DateTime UntilUtc { get; set; }
    public long Version { get; set; }
}
