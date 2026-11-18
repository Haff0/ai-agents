using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Features.Chat;
using Hrm.Domain.Chat;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Chat;

public sealed partial class ChatOrchestrator
{
    private const int MaxReplyParts = 64;
    private const int DispatchBatchSize = 100;
    private const int MaxSendAttempts = 5;
    private const int ReconcileDelayMinutes = 5;
    private const int UnconfirmedRetrySeconds = 5;
    private const int PurgeBatchSize = 500;
    private const double MinSendBackoffSeconds = 2;

    private bool UsesClientAssignedIds =>
        _channel.Capabilities.ReplyCorrelation == ReplyCorrelation.ClientAssignedId;

    private void StageReply(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        string text,
        int firstPart = 0
    )
    {
        var parts = ChatText.Parts(
            _channel.Formatter.Format(safety.Clean(text)),
            c.MaxMessageChars
        );
        if (parts.Count > MaxReplyParts)
            throw new InvalidOperationException("chat.reply_limit");
        for (var i = 0; i < parts.Count; i++)
        {
            var row = new ChatReply
            {
                TenantId = b.TenantId,
                BindingId = b.Id,
                TurnId = turn.Id,
                Part = firstPart + i,
                NextAttemptUtc = Now,
            };
            // Only channels where the client picks the id can use it before sending; others fill it after delivery.
            row.RocketId = UsesClientAssignedIds ? Marker(row) : "";
            // The preassigned id (row.RocketId) or the marker identifies the message for reconciliation and self-skip;
            // it is deliberately not repeated in the visible text.
            var body = ChatMessages.Part(i, parts.Count, parts[i]);
            row.ProtectedText = cipher.Protect(body, b.TenantId, b.Id, row.Id);
            db.Add(row);
        }
    }

    private async Task DispatchAsync(ChatBinding b, ChatConnectionInfo c, CancellationToken ct)
    {
        // A prior Unknown/DeadLetter part holds its own thread, not unrelated conversations.
        var held = new HashSet<string>();
        foreach (var (row, turn) in await PendingRepliesAsync(b, ct))
        {
            if (
                !held.Add(turn.RootId)
                || row.NextAttemptUtc > Now
                || row.Status == ChatDeliveryStatus.DeadLetter
            )
                continue;
            if (!await store.FreshAsync(b, ct) || b.SendPaused)
                return;
            if (!await MayDeliverAsync(b, c, turn, row, ct))
            {
                await CancelReplyAsync(b, row, ct);
                continue;
            }
            await DeliverOrReconcileAsync(b, c, turn, row, ct);
            return;
        }
    }

    private async Task<List<(ChatReply Reply, ChatTurn Turn)>> PendingRepliesAsync(
        ChatBinding b,
        CancellationToken ct
    )
    {
        var rows = await db.Set<ChatReply>()
            .Join(
                db.Set<ChatTurn>(),
                r => r.TurnId,
                t => t.Id,
                (r, t) => new { Reply = r, Turn = t }
            )
            .Where(x =>
                x.Reply.BindingId == b.Id
                && x.Reply.Status != ChatDeliveryStatus.Delivered
                && x.Reply.Status != ChatDeliveryStatus.Cancelled
            )
            .OrderBy(x => x.Turn.MessageUtc)
            .ThenBy(x => x.Turn.MessageId)
            .ThenBy(x => x.Reply.Part)
            .Take(DispatchBatchSize)
            .ToListAsync(ct);
        return rows.Select(x => (x.Reply, x.Turn)).ToList();
    }

    private async Task<bool> MayDeliverAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        ChatReply row,
        CancellationToken ct
    ) =>
        row.Part >= NoticePartBase
            ? await MayDeliverNoticeAsync(b, c, turn, row, ct)
            : await access.CheckAsync(b, c, turn.ActorId, turn.SubjectId, b.ProjectId.HasValue, ct)
                is not null
                && turn.MessageUtc >= await ResetUtcAsync(b, turn.RootId, ct)
                && row.ProtectedText is not null;

    /// <summary>
    /// A notice explains why a message was not answered, so it must go out after a reset or while the room has
    /// unmapped members. It carries no project data, so only the actor's own grant and room membership count.
    /// </summary>
    private async Task<bool> MayDeliverNoticeAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        ChatReply row,
        CancellationToken ct
    ) =>
        await access.CheckAsync(b, c, turn.ActorId, turn.SubjectId, projectData: false, ct)
            is not null
        && row.ProtectedText is not null;

    private async Task CancelReplyAsync(ChatBinding b, ChatReply row, CancellationToken ct)
    {
        row.Status = ChatDeliveryStatus.Cancelled;
        row.ErrorCode = AccessRevokedOrReset;
        await store.SaveAsync(b, ct);
    }

    private async Task DeliverOrReconcileAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        ChatReply row,
        CancellationToken ct
    )
    {
        var body = cipher.Unprotect(row.ProtectedText!, b.TenantId, b.Id, row.Id);
        if (row.Status is ChatDeliveryStatus.Sending or ChatDeliveryStatus.Unknown)
            await ReconcileAsync(b, c, turn, row, body, ct);
        else if (row.Attempts >= MaxSendAttempts)
            await DeadLetterAsync(b, row, ct);
        else
            await SendAsync(b, c, turn, row, body, ct);
    }

    private async Task DeadLetterAsync(ChatBinding b, ChatReply row, CancellationToken ct)
    {
        row.Status = ChatDeliveryStatus.DeadLetter;
        row.ErrorCode = "chat.send_retry_limit";
        await store.SaveAsync(b, ct);
    }

    /// <summary>Decides whether a reply with an unknown outcome reached the channel, by asking the channel.</summary>
    private async Task ReconcileAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        ChatReply row,
        string body,
        CancellationToken ct
    )
    {
        try
        {
            var found = await _channel.FindAsync(
                c,
                new ChatReplyRef(b.RoomId, turn.RootId, row.RocketId, Marker(row), turn.MessageUtc),
                ct
            );
            if (found is not null && IsOwnReply(found, b, c, turn, row, body))
            {
                row.Status = ChatDeliveryStatus.Delivered;
                row.ErrorCode = null;
                if (!UsesClientAssignedIds)
                    row.RocketId = found.MessageId;
            }
            else
            {
                row.Status = ChatDeliveryStatus.Unknown;
                row.ErrorCode = found is null
                    ? "chat.delivery_unconfirmed"
                    : "chat.delivery_mismatch";
            }
            row.NextAttemptUtc = Now.AddMinutes(ReconcileDelayMinutes);
            await store.SaveAsync(b, ct);
        }
        catch (ChatTransportException ex) when (ex.Status is not (401 or 403))
        {
            row.ErrorCode = "chat.reconcile_failed";
            row.NextAttemptUtc = Now.AddMinutes(ReconcileDelayMinutes);
            await store.SaveAsync(b, ct);
        }
    }

    private bool IsOwnReply(
        ChatInboundMessage found,
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        ChatReply row,
        string body
    ) =>
        (!UsesClientAssignedIds || found.MessageId == row.RocketId)
        && found.RoomId == b.RoomId
        && found.RootId == turn.RootId
        && found.ActorId == c.BotUserId
        && (!UsesClientAssignedIds || found.Text == body);

    /// <summary>Marks the part Sending (durable) before the single send attempt, then records the outcome.</summary>
    private async Task SendAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        ChatReply row,
        string body,
        CancellationToken ct
    )
    {
        row.Status = ChatDeliveryStatus.Sending;
        row.Attempts++;
        await store.SaveAsync(b, ct);
        try
        {
            var result = await _channel.SendAsync(
                c,
                new ChatSendRequest(b.RoomId, turn.RootId, row.RocketId, Marker(row), body),
                ct
            );
            if (!string.IsNullOrEmpty(result.ExternalId))
                row.RocketId = result.ExternalId;
            row.Status = ChatDeliveryStatus.Delivered;
            row.ErrorCode = null;
        }
        catch (ChatTransportException ex) when (ex.Status is 429 or 401 or 403)
        {
            RetryLater(b, row, ex);
        }
        catch (Exception ex)
            when (ex is not DbUpdateConcurrencyException && !ct.IsCancellationRequested)
        {
            row.Status = ChatDeliveryStatus.Unknown;
            row.ErrorCode = "chat.delivery_unconfirmed";
            row.NextAttemptUtc = Now.AddSeconds(UnconfirmedRetrySeconds);
        }
        await store.SaveAsync(b, ct);
    }

    private void RetryLater(ChatBinding b, ChatReply row, ChatTransportException ex)
    {
        row.Status = ChatDeliveryStatus.Pending;
        row.ErrorCode = ex.Code;
        row.NextAttemptUtc = Now.AddSeconds(
            BackoffSeconds(ex.RetryAfter?.TotalSeconds, row.Attempts, MinSendBackoffSeconds)
        );
        if (ex.Status is 401 or 403)
        {
            b.ReceivePaused = true;
            b.SendPaused = true;
            b.LastError = ex.Code;
        }
    }

    private async Task PurgeAsync(ChatBinding b, CancellationToken ct)
    {
        var cutoff = Now.AddDays(-_options.RetentionDays);
        var expired = await db.Set<ChatTurn>()
            .Where(x => x.BindingId == b.Id && x.CreatedUtc < cutoff && x.ProtectedText != null)
            .Take(PurgeBatchSize)
            .ToListAsync(ct);
        foreach (var row in expired)
        {
            row.ProtectedText = null;
            if (row.Status is ChatTurnStatus.Pending or ChatTurnStatus.Running)
            {
                row.Status = ChatTurnStatus.Blocked;
                row.ErrorCode = "chat.content_expired";
            }
        }
        var replyCutoff = await db.Set<ChatTurn>()
            .Where(x => x.BindingId == b.Id && x.CreatedUtc < cutoff)
            .Select(x => x.Id)
            .Take(PurgeBatchSize)
            .ToListAsync(ct);
        foreach (
            var reply in await db.Set<ChatReply>()
                .Where(x =>
                    x.BindingId == b.Id && replyCutoff.Contains(x.TurnId) && x.ProtectedText != null
                )
                .ToListAsync(ct)
        )
        {
            reply.ProtectedText = null;
            if (reply.Status != ChatDeliveryStatus.Delivered)
                reply.Status = ChatDeliveryStatus.Cancelled;
        }
        var receiptCutoff = Now.AddDays(-_options.ReceiptDays);
        var old = await db.Set<ChatTurn>()
            .Where(x => x.BindingId == b.Id && x.CreatedUtc < receiptCutoff)
            .OrderBy(x => x.CreatedUtc)
            .Take(PurgeBatchSize)
            .ToListAsync(ct);
        if (old.Count > 0)
        {
            var ids = old.Select(x => x.Id).ToArray();
            db.RemoveRange(
                await db.Set<ChatReply>().Where(x => ids.Contains(x.TurnId)).ToListAsync(ct)
            );
            db.RemoveRange(old);
        }
        await store.SaveAsync(b, ct);
    }
}
