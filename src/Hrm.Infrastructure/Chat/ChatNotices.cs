using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Features.Chat;
using Hrm.Domain.Chat;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Chat;

/// <summary>Why a turn was blocked. Only the codes in <see cref="Notices"/> are explained to the user.</summary>
public static class ChatBlockCodes
{
    public const string InputTooLong = "chat.input_too_long";
    public const string QueueFull = "chat.queue_full";
    public const string ConversationReset = "chat.conversation_reset";
    public const string AudienceNotMapped = "chat.audience_not_mapped";

    public static readonly string[] Notices =
    [
        InputTooLong,
        QueueFull,
        ConversationReset,
        AudienceNotMapped,
    ];

    /// <summary>The block code for a question that cannot be queued, or null when it can.</summary>
    public static string? ForLimits(int length, int maxChars, int queued, int maxQueue) =>
        length > maxChars ? InputTooLong
        : queued >= maxQueue ? QueueFull
        : null;
}

public sealed partial class ChatOrchestrator
{
    /// <summary>Replies from here up are system notices; they are never cancelled because the thread was reset or the room changed.</summary>
    private const int NoticePartBase = 5000;
    private const int NoticeMaxAgeMinutes = 60;
    private const int NoticeBatchSize = 50;
    private const string MutedSuffix = ".muted";

    /// <summary>
    /// Tells users why their message was not answered (too long, queue full, conversation reset, room members
    /// without project access). At most one notice per thread and reason within the configured window; people
    /// without a grant never get here because no turn is created for them.
    /// </summary>
    private async Task NotifyBlockedTurnsAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        CancellationToken ct
    )
    {
        var since = Now.AddMinutes(-NoticeMaxAgeMinutes);
        var candidates = await db.Set<ChatTurn>()
            .Where(x =>
                x.BindingId == b.Id
                && x.Status == ChatTurnStatus.Blocked
                && x.CreatedUtc >= since
                && ChatBlockCodes.Notices.Contains(x.ErrorCode!)
                && !db.Set<ChatReply>().Any(r => r.TurnId == x.Id)
            )
            .OrderBy(x => x.CreatedUtc)
            .Take(NoticeBatchSize)
            .ToListAsync(ct);
        if (candidates.Count == 0 || !await store.FreshAsync(b, ct))
            return;
        var staged = new HashSet<string>(StringComparer.Ordinal);
        foreach (var turn in candidates)
        {
            var key = turn.RootId + "|" + turn.ErrorCode;
            if (staged.Contains(key) || await NoticeSentRecentlyAsync(b, turn, ct))
            {
                turn.ErrorCode += MutedSuffix;
                continue;
            }
            StageReply(b, c, turn, NoticeText(turn.ErrorCode!), NoticePartBase);
            staged.Add(key);
        }
        await store.SaveAsync(b, ct);
    }

    private Task<bool> NoticeSentRecentlyAsync(ChatBinding b, ChatTurn turn, CancellationToken ct)
    {
        var from = turn.CreatedUtc.AddMinutes(-_options.RefusalNoticeMinutes);
        return db.Set<ChatTurn>()
            .AnyAsync(
                t =>
                    t.BindingId == b.Id
                    && t.RootId == turn.RootId
                    && t.ErrorCode == turn.ErrorCode
                    && t.Id != turn.Id
                    && t.CreatedUtc >= from
                    && db.Set<ChatReply>().Any(r => r.TurnId == t.Id && r.Part >= NoticePartBase),
                ct
            );
    }

    private string NoticeText(string code) =>
        code switch
        {
            ChatBlockCodes.InputTooLong => ChatMessages.BlockedTooLong(_options.MaxInputChars),
            ChatBlockCodes.QueueFull => ChatMessages.BlockedBusy,
            ChatBlockCodes.ConversationReset => ChatMessages.BlockedReset,
            _ => ChatMessages.BlockedAudience,
        };

    /// <summary>The code to record when access is refused; unknown reasons stay silent for the user.</summary>
    private static string BlockCode(AccessDenial denial, bool afterReset) =>
        denial == AccessDenial.AudienceNotMapped ? ChatBlockCodes.AudienceNotMapped
        : denial == AccessDenial.None && afterReset ? ChatBlockCodes.ConversationReset
        : AccessRevokedOrReset;
}
