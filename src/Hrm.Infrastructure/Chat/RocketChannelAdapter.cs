using Hrm.Application.Abstractions.Chat;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

/// <summary>Wraps <see cref="IRocketChatClient"/> as the first <see cref="IChatChannel"/>. Behaviour is unchanged.</summary>
public sealed class RocketChannelAdapter(
    IRocketChatClient client,
    IOptions<RocketChatOptions> options
) : IChatChannel
{
    private static readonly IChatFormatter PlainFormatter = new PlainChatFormatter();

    public string Kind => ChatChannelKind.Rocket;

    public bool Enabled => options.Value.Enabled;

    public ChatChannelCapabilities Capabilities { get; } =
        new(
            SupportsPull: true,
            SupportsPush: false,
            ReplyCorrelation: ReplyCorrelation.ClientAssignedId,
            ThreadModel: ChatThreadModel.RootMessageId,
            SupportsMemberList: true,
            BotSelfEventsVisible: true
        );

    public IChatFormatter Formatter => PlainFormatter;

    public IReadOnlyList<ChatConnectionInfo> Connections =>
        options.Value.Enabled ? options.Value.Connections.Select(ToInfo).ToArray() : [];

    public bool ValidId(string? id) => RocketChatClient.ValidId(id);

    public void RequireProfile(ChatConnectionInfo connection) =>
        RocketChatClient.RequireProfile(Raw(connection));

    public async Task<string> VerifyIdentityAsync(
        ChatConnectionInfo connection,
        CancellationToken ct
    )
    {
        var raw = Raw(connection);
        await client.VerifyIdentityAsync(raw, ct);
        return raw.UserId;
    }

    public Task<IReadOnlyList<string>> MembersAsync(
        ChatConnectionInfo connection,
        string roomId,
        string roomKind,
        CancellationToken ct
    ) => client.MembersAsync(Raw(connection), roomId, roomKind, ct);

    public async Task<ChatInboundBatch> ReadAsync(
        ChatConnectionInfo connection,
        string roomId,
        string roomKind,
        DateTime since,
        DateTime until,
        CancellationToken ct
    )
    {
        var batch = await client.ReadAsync(Raw(connection), roomId, roomKind, since, until, ct);
        return new ChatInboundBatch(batch.Messages.Select(x => ToInbound(connection, x)).ToArray());
    }

    public async Task<IReadOnlyList<ChatInboundMessage>> ThreadAsync(
        ChatConnectionInfo connection,
        string roomId,
        string rootId,
        DateTime anchor,
        CancellationToken ct
    ) =>
        (await client.ThreadAsync(Raw(connection), roomId, rootId, anchor, ct))
            .Select(x => ToInbound(connection, x))
            .ToArray();

    public async Task<ChatInboundMessage?> FindAsync(
        ChatConnectionInfo connection,
        ChatReplyRef reply,
        CancellationToken ct
    )
    {
        var found = await client.FindAsync(Raw(connection), reply.ExternalId, ct);
        return found is null ? null : ToInbound(connection, found);
    }

    public async Task<ChatSendResult> SendAsync(
        ChatConnectionInfo connection,
        ChatSendRequest request,
        CancellationToken ct
    )
    {
        await client.SendAsync(
            Raw(connection),
            request.RoomId,
            request.RootId,
            request.ClientId,
            request.Text,
            ct
        );
        return new ChatSendResult(request.ClientId);
    }

    private RocketConnection Raw(ChatConnectionInfo connection) =>
        options.Value.Connections.SingleOrDefault(x => x.Id == connection.Id)
        ?? throw new ChatTransportException("chat.connection_unavailable");

    private static ChatConnectionInfo ToInfo(RocketConnection c) =>
        new(
            ChatChannelKind.Rocket,
            c.Id,
            c.TenantId,
            c.UserId,
            c.MaxMessageChars,
            c.RoomIds.ToArray(),
            ChatTransport.Pull
        );

    private static ChatInboundMessage ToInbound(ChatConnectionInfo c, RocketMessage m) =>
        new(
            ChatChannelKind.Rocket,
            c.Id,
            m.RoomId,
            m.RootId,
            m.Id,
            m.ActorId,
            m.Text,
            m.CreatedUtc,
            m.UpdatedUtc,
            m.Edited,
            m.System
        );
}
