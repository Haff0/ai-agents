using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Chat;

public enum ChatTurnStatus
{
    Pending,
    Running,
    Completed,
    Blocked,
    Unknown,
    DeadLetter,
}

public enum ChatDeliveryStatus
{
    Pending,
    Sending,
    Delivered,
    Unknown,
    DeadLetter,
    Cancelled,
}

/// <summary>The message receipt outlives encrypted text retention. Edits never create a second turn.</summary>
public sealed class ChatTurn : ITenantScoped
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid BindingId { get; set; }
    public string MessageId { get; set; } = "";
    public string RootId { get; set; } = "";
    public string ActorId { get; set; } = "";
    public string SubjectId { get; set; } = "";
    public DateTime MessageUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public ChatTurnStatus Status { get; set; }
    public string? ProtectedText { get; set; }
    public string? ErrorCode { get; set; }
    public DateTime? BudgetUtc { get; set; }
    public decimal ReservedUsd { get; set; }
    public decimal? CostUsd { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public string? Model { get; set; }
    public string? PromptHash { get; set; }
    public Guid? WorkRequestId { get; set; }
    public string? WorkStatus { get; set; }
    public bool IsProposal { get; set; }
    public DateTime? ConfirmationExpiresUtc { get; set; }
}

/// <summary>RocketId is the external message id of the channel. It exists before HTTP only when the channel lets the client choose it (Rocket); otherwise it is empty until delivery is proven. Unknown delivery requires reconciliation, never an automatic new send.</summary>
public sealed class ChatReply : ITenantScoped
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid BindingId { get; set; }
    public Guid TurnId { get; set; }
    public int Part { get; set; }
    public string RocketId { get; set; } = "";
    public string? ProtectedText { get; set; }
    public ChatDeliveryStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public string? ErrorCode { get; set; }
}
