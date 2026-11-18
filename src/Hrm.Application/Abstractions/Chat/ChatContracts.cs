namespace Hrm.Application.Abstractions.Chat;

public sealed record RocketMessage(
    string Id,
    string RoomId,
    string RootId,
    string ActorId,
    string Text,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    bool Edited = false,
    bool System = false
);

public sealed record RocketBatch(IReadOnlyList<RocketMessage> Messages);

public sealed record SupporterInput(
    string Question,
    IReadOnlyList<RocketMessage> Context,
    string? SharedProjectKnowledge
);

public sealed record SupporterAnswer(
    string Text,
    decimal? CostUsd,
    long? InputTokens,
    long? OutputTokens,
    string? Model,
    string PromptHash
);

public interface ISupporterResponder
{
    Task<SupporterAnswer> RespondAsync(SupporterInput input, CancellationToken ct);
}

public interface IRocketChatClient
{
    Task VerifyIdentityAsync(RocketConnection connection, CancellationToken ct);
    Task<IReadOnlyList<string>> MembersAsync(
        RocketConnection connection,
        string roomId,
        string kind,
        CancellationToken ct
    );
    Task<RocketBatch> ReadAsync(
        RocketConnection connection,
        string roomId,
        string kind,
        DateTime since,
        DateTime until,
        CancellationToken ct
    );
    Task<IReadOnlyList<RocketMessage>> ThreadAsync(
        RocketConnection connection,
        string roomId,
        string rootId,
        DateTime anchor,
        CancellationToken ct
    );
    Task<RocketMessage?> FindAsync(RocketConnection connection, string id, CancellationToken ct);
    Task SendAsync(
        RocketConnection connection,
        string roomId,
        string rootId,
        string id,
        string text,
        CancellationToken ct
    );
}

public sealed class ChatTransportException(
    string code,
    int? status = null,
    TimeSpan? retryAfter = null
) : Exception(code)
{
    public string Code { get; } = code;
    public int? Status { get; } = status;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
