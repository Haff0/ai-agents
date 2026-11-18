namespace Hrm.Application.Abstractions.Chat;

/// <summary>A platform delivery as received on the push endpoint. Headers keep the platform's own names.</summary>
public sealed record ChatInboundRequest(
    IReadOnlyDictionary<string, string> Headers,
    byte[] Body,
    DateTimeOffset ReceivedUtc
)
{
    public string Header(string name) =>
        Headers
            .FirstOrDefault(x => string.Equals(x.Key, name, StringComparison.OrdinalIgnoreCase))
            .Value
        ?? "";
}

public enum ChatInboundStatus
{
    Accepted,
    Challenge,
    Ignored,
    Unauthorized,
    BadRequest,
}

/// <summary>
/// Result of platform authentication. <see cref="Reason"/> is a stable code, never platform content or a secret.
/// </summary>
public sealed record ChatInboundVerdict(
    ChatInboundStatus Status,
    string Reason = "",
    string? ChallengeBody = null,
    IReadOnlyList<ChatInboundMessage>? Messages = null
)
{
    public static ChatInboundVerdict Reject(string reason) =>
        new(ChatInboundStatus.Unauthorized, reason);

    public static ChatInboundVerdict Bad(string reason) =>
        new(ChatInboundStatus.BadRequest, reason);

    public static ChatInboundVerdict Ignore(string reason = "") =>
        new(ChatInboundStatus.Ignored, reason);

    public static ChatInboundVerdict Challenge(string body) =>
        new(ChatInboundStatus.Challenge, "", body);

    public static ChatInboundVerdict Accept(IReadOnlyList<ChatInboundMessage> messages) =>
        new(ChatInboundStatus.Accepted, "", null, messages);
}

/// <summary>Platform-specific authentication and normalisation for the push path. Implemented by push-capable adapters.</summary>
public interface IChatInboundVerifier
{
    string Kind { get; }

    Task<ChatInboundVerdict> VerifyAsync(
        ChatConnectionInfo connection,
        ChatInboundRequest request,
        CancellationToken ct
    );
}

public sealed record ChatInboundResult(int StatusCode, string? Body = null);

/// <summary>Single entry point for push deliveries: verify, normalise, write inbox + receipt, acknowledge fast.</summary>
public interface IChatInboundGateway
{
    Task<ChatInboundResult> AcceptAsync(
        string channel,
        string connectionId,
        ChatInboundRequest request,
        CancellationToken ct
    );

    /// <summary>For transports that are already authenticated (a held socket): normalised messages only.</summary>
    Task<int> IngestAsync(
        string channel,
        string connectionId,
        IReadOnlyList<ChatInboundMessage> messages,
        CancellationToken ct
    );
}
