using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Chat;

public sealed class ChatBinding : ITenantScoped
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }

    /// <summary>Channel key (rocket, slack, teams). Existing rows read as rocket.</summary>
    public string Channel { get; set; } = "rocket";
    public string ConnectionId { get; set; } = "";
    public string RoomId { get; set; } = "";
    public string RoomKind { get; set; } = "c";
    public Guid? ProjectId { get; set; }
    public bool ReceivePaused { get; set; } = true;
    public bool SendPaused { get; set; } = true;
    public bool Disconnected { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime AcceptAfterUtc { get; set; }
    public DateTime CheckpointUtc { get; set; }
    public DateTime NextPollUtc { get; set; }
    public string? LastError { get; set; }
    public int Failures { get; set; }
    public long Version { get; set; }
}

public sealed class ChatGrant : ITenantScoped
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid BindingId { get; set; }
    public string RocketUserId { get; set; } = "";
    public string SubjectId { get; set; } = "";
    public bool Support { get; set; }
    public bool ProjectRead { get; set; }
    public bool WorkCreate { get; set; }
}

public sealed class ChatConversation : ITenantScoped
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid BindingId { get; set; }
    public string RootId { get; set; } = "";
    public DateTime ResetUtc { get; set; }
}
