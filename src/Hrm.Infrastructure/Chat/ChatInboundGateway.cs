using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Chat;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

/// <summary>
/// Push path of the inbox. It only authenticates, normalises and writes the turn + receipt, then acknowledges;
/// membership, quota and AI work run later in the Worker (<see cref="ChatOrchestrator"/>), so the platform ack
/// deadline never depends on a model call.
/// </summary>
public sealed class ChatInboundGateway(
    AppDbContext db,
    IChatChannelRegistry channels,
    IEnumerable<IChatInboundVerifier> verifiers,
    ChatContentProtector cipher,
    ChatSafety safety,
    IOptions<RocketChatOptions> settings,
    TimeProvider time,
    IAuditLog audit,
    ITenantContextAccessor tenant
) : IChatInboundGateway
{
    private readonly RocketChatOptions _options = settings.Value;

    public async Task<ChatInboundResult> AcceptAsync(
        string channelKind,
        string connectionId,
        ChatInboundRequest request,
        CancellationToken ct
    )
    {
        var (connection, verifier) = Resolve(channelKind, connectionId, push: true);
        if (connection is null || verifier is null)
            return new ChatInboundResult(404);
        var verdict = await verifier.VerifyAsync(connection, request, ct);
        switch (verdict.Status)
        {
            case ChatInboundStatus.Unauthorized:
                tenant.SetTenant(connection.TenantId, "haff-gateway");
                audit.Append(
                    new AuditRecord(
                        "chat.event_rejected",
                        "ChatConnection",
                        connection.Id,
                        Metadata: new Dictionary<string, object?>
                        {
                            { "channel", channelKind },
                            { "reason", verdict.Reason },
                        },
                        TenantId: connection.TenantId
                    )
                );
                await db.SaveChangesAsync(ct);
                return new ChatInboundResult(401);
            case ChatInboundStatus.BadRequest:
                return new ChatInboundResult(400);
            case ChatInboundStatus.Challenge:
                return new ChatInboundResult(200, verdict.ChallengeBody);
            case ChatInboundStatus.Ignored:
                return new ChatInboundResult(200);
        }
        await IngestCoreAsync(connection, verdict.Messages ?? [], ct);
        return new ChatInboundResult(200);
    }

    public async Task<int> IngestAsync(
        string channelKind,
        string connectionId,
        IReadOnlyList<ChatInboundMessage> messages,
        CancellationToken ct
    )
    {
        var (connection, _) = Resolve(channelKind, connectionId, push: false);
        return connection is null ? 0 : await IngestCoreAsync(connection, messages, ct);
    }

    private (ChatConnectionInfo? Connection, IChatInboundVerifier? Verifier) Resolve(
        string channelKind,
        string connectionId,
        bool push
    )
    {
        if (!_options.Enabled || channels.Find(channelKind) is not { } channel)
            return (null, null);
        var connection = channel.Connections.SingleOrDefault(x => x.Id == connectionId);
        var verifier = verifiers.FirstOrDefault(x => x.Kind == channelKind);
        if (connection is null || !channel.Capabilities.SupportsPush)
            return (null, null);
        // The HTTP endpoint only serves connections configured for it; sockets are fed by the Worker instead.
        if (push && (connection.Transport != ChatTransport.Push || verifier is null))
            return (null, null);
        if (!push && connection.Transport != ChatTransport.Socket)
            return (null, null);
        return (connection, verifier);
    }

    private async Task<int> IngestCoreAsync(
        ChatConnectionInfo connection,
        IReadOnlyList<ChatInboundMessage> messages,
        CancellationToken ct
    )
    {
        if (messages.Count == 0)
            return 0;
        tenant.SetTenant(connection.TenantId, "haff-gateway");
        var now = time.GetUtcNow().UtcDateTime;
        var accepted = 0;
        foreach (var message in messages.Take(50))
        {
            var binding = await db.Set<ChatBinding>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.Channel == connection.Channel
                        && x.ConnectionId == connection.Id
                        && x.RoomId == message.RoomId
                        && !x.Disconnected
                        && !x.ReceivePaused,
                    ct
                );
            var question = HaffTrigger.Parse(message.Text, message.Edited, message.System);
            if (
                binding is null
                || question is null
                || message.ActorId == connection.BotUserId
                || message.CreatedUtc < binding.AcceptAfterUtc
                || !connection.RoomIds.Contains(message.RoomId, StringComparer.Ordinal)
            )
                continue;
            var grant = await db.Set<ChatGrant>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.BindingId == binding.Id && x.Support && x.RocketUserId == message.ActorId,
                    ct
                );
            if (grant is null)
                continue;
            // A reply of ours must never become a turn (push channels may echo the bot's own messages),
            // and a message already received on the other path is a duplicate.
            if (
                await db.Set<ChatReply>()
                    .AnyAsync(x => x.BindingId == binding.Id && x.RocketId == message.MessageId, ct)
                || await db.Set<ChatTurn>()
                    .AnyAsync(
                        x => x.BindingId == binding.Id && x.MessageId == message.MessageId,
                        ct
                    )
            )
                continue;
            var queued = await db.Set<ChatTurn>()
                .CountAsync(
                    x => x.Status == ChatTurnStatus.Pending || x.Status == ChatTurnStatus.Running,
                    ct
                );
            var row = new ChatTurn
            {
                TenantId = binding.TenantId,
                BindingId = binding.Id,
                MessageId = message.MessageId,
                RootId = message.RootId,
                ActorId = message.ActorId,
                SubjectId = grant.SubjectId,
                MessageUtc = message.CreatedUtc,
                CreatedUtc = now,
            };
            if (
                ChatBlockCodes.ForLimits(
                    question.Length,
                    _options.MaxInputChars,
                    queued,
                    _options.MaxQueue
                ) is
                { } limitCode
            )
            {
                row.Status = ChatTurnStatus.Blocked;
                row.ErrorCode = limitCode;
            }
            else
                row.ProtectedText = cipher.Protect(
                    safety.Clean(question),
                    binding.TenantId,
                    binding.Id,
                    row.Id
                );
            db.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
                accepted++;
            }
            catch (DbUpdateException)
            {
                // The same (binding, message) receipt won the race on the other path or a platform retry.
                db.Entry(row).State = EntityState.Detached;
            }
        }
        return accepted;
    }
}
