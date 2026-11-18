using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Pagination;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Chat;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Pagination;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

public sealed partial class ChatAdminService
{
    public async Task ResetAsync(Guid id, string root, CancellationToken ct)
    {
        var b = await BindingAsync(id, ct);
        if (!ValidId(b.Channel, root))
            throw new ChatAdminException(400, "chat.invalid_root");
        var conversation = await db.Set<ChatConversation>()
            .SingleOrDefaultAsync(x => x.BindingId == id && x.RootId == root, ct);
        if (conversation is null)
        {
            conversation = new ChatConversation
            {
                TenantId = b.TenantId,
                BindingId = id,
                RootId = root,
            };
            db.Add(conversation);
        }
        conversation.ResetUtc = Now;
        var turns = await db.Set<ChatTurn>()
            .Where(x => x.BindingId == id && x.RootId == root)
            .ToListAsync(ct);
        foreach (var turn in turns)
        {
            turn.ProtectedText = null;
            if (turn.Status is ChatTurnStatus.Pending or ChatTurnStatus.Running)
                turn.Status = ChatTurnStatus.Blocked;
        }
        var ids = turns.Select(x => x.Id).ToArray();
        foreach (
            var r in await db.Set<ChatReply>().Where(x => ids.Contains(x.TurnId)).ToListAsync(ct)
        )
        {
            r.ProtectedText = null;
            if (r.Status != ChatDeliveryStatus.Delivered)
                r.Status = ChatDeliveryStatus.Cancelled;
        }
        await SaveAsync(b, "reset", ct);
    }

    public async Task<IReadOnlyList<ChatTurnInfo>> TurnsAsync(
        Guid id,
        CursorPosition page,
        CancellationToken ct
    )
    {
        await BindingAsync(id, ct);
        return await db.Set<ChatTurn>()
            .AsNoTracking()
            .Where(x => x.BindingId == id)
            .Seek(page)
            .Select(x => new ChatTurnInfo(
                x.Id,
                x.CreatedUtc,
                x.MessageId,
                x.RootId,
                x.ActorId,
                x.Status,
                x.ErrorCode,
                x.ReservedUsd,
                x.CostUsd,
                x.WorkRequestId
            ))
            .ToArrayAsync(ct);
    }

    public async Task<IReadOnlyList<ChatReplyInfo>> RepliesAsync(
        Guid id,
        Guid turnId,
        int afterPart,
        int limit,
        CancellationToken ct
    )
    {
        await BindingAsync(id, ct);
        return await db.Set<ChatReply>()
            .Where(x => x.BindingId == id && x.TurnId == turnId && x.Part > afterPart)
            .OrderBy(x => x.Part)
            .Take(limit + 1)
            .Select(x => new ChatReplyInfo(
                x.Id,
                x.Part,
                x.RocketId,
                x.Status,
                x.Attempts,
                x.ErrorCode
            ))
            .ToArrayAsync(ct);
    }

    public async Task ResolveAsync(
        Guid id,
        Guid turnId,
        Guid? replyId,
        string action,
        string? evidence,
        CancellationToken ct
    )
    {
        var b = await BindingAsync(id, ct);
        var turn =
            await db.Set<ChatTurn>()
                .SingleOrDefaultAsync(x => x.Id == turnId && x.BindingId == id, ct)
            ?? throw new ChatAdminException(404, "chat.turn_not_found");
        if (replyId is { } rid)
        {
            var r =
                await db.Set<ChatReply>()
                    .SingleOrDefaultAsync(x => x.Id == rid && x.TurnId == turnId, ct)
                ?? throw new ChatAdminException(404, "chat.reply_not_found");
            if (action == "discard")
                r.Status = ChatDeliveryStatus.Cancelled;
            else if (
                action == "retry"
                && r.Status == ChatDeliveryStatus.DeadLetter
                && r.ProtectedText is not null
            )
            {
                r.Status = ChatDeliveryStatus.Pending;
                r.Attempts = 0;
                r.NextAttemptUtc = Now;
            }
            else if (
                action == "delivered"
                && r.Status == ChatDeliveryStatus.Unknown
                && !string.IsNullOrWhiteSpace(evidence)
                && evidence.Length <= 200
            )
                r.Status = ChatDeliveryStatus.Delivered;
            else
                throw new ChatAdminException(409, "chat.unsafe_resolution");
        }
        else if (
            action == "discard"
            && turn.Status
                is ChatTurnStatus.Unknown
                    or ChatTurnStatus.DeadLetter
                    or ChatTurnStatus.Blocked
        )
        {
            turn.Status = ChatTurnStatus.Blocked;
            turn.ProtectedText = null;
        }
        else if (
            action == "retry"
            && turn.Status is ChatTurnStatus.DeadLetter or ChatTurnStatus.Blocked
            && turn.ReservedUsd == 0
            && turn.ProtectedText is not null
        )
        {
            turn.Status = ChatTurnStatus.Pending;
            turn.ErrorCode = null;
        }
        else
            throw new ChatAdminException(409, "chat.unsafe_resolution");
        var hash = evidence is null
            ? null
            : Convert
                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evidence)))
                .ToLowerInvariant();
        audit.Append(
            new AuditRecord(
                "chat.resolve",
                "ChatTurn",
                turn.Id.ToString(),
                Metadata: new Dictionary<string, object?>
                {
                    { "resolution", action },
                    { "evidenceHash", hash },
                },
                TenantId: b.TenantId
            )
        );
        await SaveAsync(b, "resolve", ct);
    }
}
