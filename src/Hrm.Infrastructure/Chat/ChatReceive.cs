using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Features.Chat;
using Hrm.Domain.Chat;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Chat;

public sealed partial class ChatOrchestrator
{
    private const int ReadOverlapSeconds = 30;
    private const int MaxBatchMessages = 5000;

    /// <summary>What the binding already knows, so a re-read overlap never creates a second turn for the same message.</summary>
    private sealed class Inbox
    {
        public required HashSet<string> Known { get; init; }
        public required HashSet<string> Sent { get; init; }
        public required HashSet<string> Engaged { get; init; }
        public required int Queued { get; set; }
    }

    private async Task ReceiveAsync(ChatBinding b, ChatConnectionInfo c, CancellationToken ct)
    {
        var until = Now;
        var members = await _channel.MembersAsync(c, b.RoomId, b.RoomKind, ct);
        var grants = await db.Set<ChatGrant>()
            .AsNoTracking()
            .Where(x => x.BindingId == b.Id && x.Support)
            .ToListAsync(ct);
        var batch = await _channel.ReadAsync(
            c,
            b.RoomId,
            b.RoomKind,
            b.CheckpointUtc.AddSeconds(-ReadOverlapSeconds),
            until,
            ct
        );
        if (batch.Messages.Count > MaxBatchMessages)
            throw new ChatTransportException("rocket.batch_limit");
        var inbox = await LoadInboxAsync(b, ct);
        foreach (
            var m in batch
                .Messages.OrderBy(x => x.CreatedUtc)
                .ThenBy(x => x.MessageId, StringComparer.Ordinal)
        )
        {
            if (TryCreateTurn(b, m, grants, members, inbox, until) is not { } row)
                continue;
            db.Add(row);
            inbox.Known.Add(row.MessageId);
            inbox.Engaged.Add(row.RootId);
            Accepted.Add(1, ChannelTag(b));
        }
        b.CheckpointUtc = until;
        audit.Append(
            new AuditRecord("chat.sync", "ChatBinding", b.Id.ToString(), TenantId: b.TenantId)
        );
        await store.SaveAsync(b, ct); // inbox and checkpoint advance together after every remote page completed
        Lag.Record(Math.Max(0, (Now - until).TotalSeconds), ChannelTag(b));
    }

    private async Task<Inbox> LoadInboxAsync(ChatBinding b, CancellationToken ct)
    {
        var known = (
            await db.Set<ChatTurn>()
                .Where(x => x.BindingId == b.Id)
                .Select(x => x.MessageId)
                .ToListAsync(ct)
        ).ToHashSet(StringComparer.Ordinal);
        var sent = (
            await db.Set<ChatReply>()
                .Where(x => x.BindingId == b.Id)
                .Select(x => x.RocketId)
                .ToListAsync(ct)
        ).ToHashSet(StringComparer.Ordinal);
        var queued = await db.Set<ChatTurn>()
            .CountAsync(
                x => x.Status == ChatTurnStatus.Pending || x.Status == ChatTurnStatus.Running,
                ct
            );
        return new Inbox
        {
            Known = known,
            Sent = sent,
            Queued = queued,
            Engaged = await EngagedThreadsAsync(b, ct),
        };
    }

    /// <summary>A new turn for a message that triggers Haff, from a granted member, not seen before; otherwise null.</summary>
    private ChatTurn? TryCreateTurn(
        ChatBinding b,
        ChatInboundMessage m,
        IReadOnlyList<ChatGrant> grants,
        IReadOnlyList<string> members,
        Inbox inbox,
        DateTime until
    )
    {
        // A reply inside a thread Haff already took part in continues the conversation without a new trigger.
        var question = HaffTrigger.Parse(m.Text, m.Edited, m.System) ?? FollowUp(m, inbox.Engaged);
        var grant = grants.SingleOrDefault(x => x.RocketUserId == m.ActorId);
        if (
            question is null
            || inbox.Known.Contains(m.MessageId)
            || inbox.Sent.Contains(m.MessageId)
            || m.CreatedUtc < b.AcceptAfterUtc
            || m.CreatedUtc > until
            || m.UpdatedUtc > until
            || m.RoomId != b.RoomId
            || grant is null
            || !members.Contains(m.ActorId, StringComparer.Ordinal)
        )
            return null;
        var row = new ChatTurn
        {
            TenantId = b.TenantId,
            BindingId = b.Id,
            MessageId = m.MessageId,
            RootId = m.RootId,
            ActorId = m.ActorId,
            SubjectId = grant.SubjectId,
            MessageUtc = m.CreatedUtc,
            CreatedUtc = Now,
        };
        if (
            ChatBlockCodes.ForLimits(
                question.Length,
                _options.MaxInputChars,
                inbox.Queued,
                _options.MaxQueue
            ) is
            { } limitCode
        )
        {
            row.Status = ChatTurnStatus.Blocked;
            row.ErrorCode = limitCode;
        }
        else
        {
            row.ProtectedText = cipher.Protect(safety.Clean(question), b.TenantId, b.Id, row.Id);
            inbox.Queued++;
        }
        return row;
    }

    /// <summary>Thread roots with a turn newer than the conversation's reset boundary.</summary>
    private async Task<HashSet<string>> EngagedThreadsAsync(ChatBinding b, CancellationToken ct)
    {
        var resets = await db.Set<ChatConversation>()
            .AsNoTracking()
            .Where(x => x.BindingId == b.Id)
            .ToDictionaryAsync(x => x.RootId, x => x.ResetUtc, StringComparer.Ordinal, ct);
        var turns = await db.Set<ChatTurn>()
            .AsNoTracking()
            .Where(x => x.BindingId == b.Id)
            .Select(x => new { x.RootId, x.MessageUtc })
            .ToListAsync(ct);
        return turns
            .Where(t => !resets.TryGetValue(t.RootId, out var reset) || t.MessageUtc >= reset)
            .Select(t => t.RootId)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Plain text of a thread reply in an engaged thread. Slash commands still need an explicit trigger, and
    /// Haff's own header never starts a turn.
    /// </summary>
    private static string? FollowUp(ChatInboundMessage m, HashSet<string> engaged)
    {
        if (m.Edited || m.System || m.RootId == m.MessageId || !engaged.Contains(m.RootId))
            return null;
        var text = m.Text.Trim();
        return
            text.Length == 0
            || text[0] == '/'
            || text.StartsWith(ChatText.Identity, StringComparison.Ordinal)
            ? null
            : text;
    }
}
