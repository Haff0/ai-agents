namespace Hrm.Application.Abstractions.Chat;

/// <summary>Stable lowercase channel keys stored in <c>ChatBinding.Channel</c>.</summary>
public static class ChatChannelKind
{
    public const string Rocket = "rocket";
    public const string Slack = "slack";
    public const string Teams = "teams";

    public static readonly IReadOnlyList<string> All = [Rocket, Slack, Teams];

    public static bool IsKnown(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);
}

/// <summary>How a sent reply is proven delivered after an unknown outcome (plan 053, "ReplyCorrelation").</summary>
public enum ReplyCorrelation
{
    /// <summary>The client chooses the platform message id before sending (Rocket.Chat).</summary>
    ClientAssignedId,

    /// <summary>The platform assigns the id; a server-made marker travels in the message and is searched in the thread.</summary>
    MarkerLookup,

    /// <summary>Only the platform id returned by a successful send exists; anything else is Unknown.</summary>
    ServerIdOnly,
}

public enum ChatThreadModel
{
    /// <summary>A thread is addressed by the id of its first message.</summary>
    RootMessageId,
}

public sealed record ChatChannelCapabilities(
    bool SupportsPull,
    bool SupportsPush,
    ReplyCorrelation ReplyCorrelation,
    ChatThreadModel ThreadModel,
    bool SupportsMemberList,
    bool BotSelfEventsVisible
);

/// <summary>Channel-neutral, secret-free view of one configured connection.</summary>
public sealed record ChatConnectionInfo(
    string Channel,
    string Id,
    Guid TenantId,
    string BotUserId,
    int MaxMessageChars,
    IReadOnlyList<string> RoomIds,
    ChatTransport Transport
);

public enum ChatTransport
{
    Pull,
    Push,
    Socket,
}

/// <summary>Normalised message from any channel. Independent of the platform wire format.</summary>
public sealed record ChatInboundMessage(
    string Channel,
    string ConnectionId,
    string RoomId,
    string RootId,
    string MessageId,
    string ActorId,
    string Text,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    bool Edited = false,
    bool System = false
)
{
    /// <summary>The prompt/context layer still uses <see cref="RocketMessage"/> (kept for compatibility).</summary>
    public RocketMessage ToMessage() =>
        new(MessageId, RoomId, RootId, ActorId, Text, CreatedUtc, UpdatedUtc, Edited, System);
}

public sealed record ChatInboundBatch(IReadOnlyList<ChatInboundMessage> Messages);

public sealed record ChatSendRequest(
    string RoomId,
    string RootId,
    string ClientId,
    string Marker,
    string Text
);

/// <summary>ExternalId is the platform id when known; null means the platform did not return one.</summary>
public sealed record ChatSendResult(string? ExternalId);

public sealed record ChatReplyRef(
    string RoomId,
    string RootId,
    string ExternalId,
    string Marker,
    DateTime SinceUtc
);

/// <summary>Cleans AI/user text for a platform's markup. Must never let text become an active element.</summary>
public interface IChatFormatter
{
    string Format(string cleanedText);
}

public interface IChatChannel
{
    string Kind { get; }

    /// <summary>False when the channel is configured off. A disabled channel is not in the registry.</summary>
    bool Enabled { get; }
    ChatChannelCapabilities Capabilities { get; }
    IChatFormatter Formatter { get; }

    /// <summary>Connections that are configured and enabled for this channel (secret-free).</summary>
    IReadOnlyList<ChatConnectionInfo> Connections { get; }

    bool ValidId(string? id);

    /// <summary>Throws <see cref="ChatTransportException"/> when the connection profile is not usable.</summary>
    void RequireProfile(ChatConnectionInfo connection);

    /// <summary>Returns the bot user id after the platform confirmed identity and tenant/team.</summary>
    Task<string> VerifyIdentityAsync(ChatConnectionInfo connection, CancellationToken ct);

    Task<IReadOnlyList<string>> MembersAsync(
        ChatConnectionInfo connection,
        string roomId,
        string roomKind,
        CancellationToken ct
    );

    Task<ChatInboundBatch> ReadAsync(
        ChatConnectionInfo connection,
        string roomId,
        string roomKind,
        DateTime since,
        DateTime until,
        CancellationToken ct
    );

    Task<IReadOnlyList<ChatInboundMessage>> ThreadAsync(
        ChatConnectionInfo connection,
        string roomId,
        string rootId,
        DateTime anchor,
        CancellationToken ct
    );

    Task<ChatInboundMessage?> FindAsync(
        ChatConnectionInfo connection,
        ChatReplyRef reply,
        CancellationToken ct
    );

    Task<ChatSendResult> SendAsync(
        ChatConnectionInfo connection,
        ChatSendRequest request,
        CancellationToken ct
    );
}

public interface IChatChannelRegistry
{
    IReadOnlyList<IChatChannel> All { get; }

    IChatChannel? Find(string? kind);
}

/// <summary>Lets a channel adapter tell the redactor which secret values it holds, so they never reach a model or a reply.</summary>
public interface IChatSecretSource
{
    IEnumerable<string> SecretValues();
}
