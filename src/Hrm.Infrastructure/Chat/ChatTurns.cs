using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Features.Chat;
using Hrm.Domain.Chat;
using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Chat;

public sealed partial class ChatOrchestrator
{
    private const string AccessRevokedOrReset = "chat.access_revoked_or_reset";
    private const int TurnBatchSize = 100;
    private const int QuotaWindowMinutes = 10;

    private async Task ProcessTurnAsync(ChatBinding b, ChatConnectionInfo c, CancellationToken ct)
    {
        var turn = await NextPendingTurnAsync(b, ct);
        if (turn is null || !await store.FreshAsync(b, ct) || b.SendPaused)
            return;
        var decision = await access.EvaluateAsync(
            b,
            c,
            turn.ActorId,
            turn.SubjectId,
            b.ProjectId.HasValue,
            ct
        );
        var reset = await ResetUtcAsync(b, turn.RootId, ct);
        var afterReset = turn.MessageUtc < reset;
        if (decision.Grant is not { } grant || afterReset || turn.ProtectedText is null)
        {
            await BlockAsync(b, turn, BlockCode(decision.Denial, afterReset), ct);
            return;
        }
        if (await BrakeBlocksAsync(b, ct))
        {
            await BlockWithReplyAsync(b, c, turn, "chat.cost_brake", ChatMessages.CostBrake, ct);
            return;
        }
        var question = cipher.Unprotect(turn.ProtectedText, b.TenantId, b.Id, turn.Id);
        if (await HandleWorkAsync(b, c, turn, grant, question, ct))
            return;
        if (!await TryAnswerWithoutAiAsync(b, c, turn, question, ct))
            await AnswerAsync(b, c, turn, question, reset, ct);
    }

    // Phanh chi phí chỉ dừng lượt chat mới của project bị phanh; phòng không gắn project không bị ảnh hưởng.
    private async Task<bool> BrakeBlocksAsync(ChatBinding b, CancellationToken ct) =>
        b.ProjectId is { } project
        && await brake.BlocksAsync(b.TenantId, project, RunTriggerSources.Chat, ct);

    /// <summary>Handles an empty question and the quota stop; returns true when the turn is finished without calling the provider.</summary>
    private async Task<bool> TryAnswerWithoutAiAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        string question,
        CancellationToken ct
    )
    {
        if (question.Length == 0)
            await CompleteWithReplyAsync(b, c, turn, ChatMessages.AskWhatYouNeed, ct);
        else if (await ExceededQuotaAsync(turn, ct) is { } limit)
            await BlockWithReplyAsync(b, c, turn, "chat.quota_exceeded", QuotaMessage(limit), ct);
        else
            return false;
        return true;
    }

    private enum QuotaLimit
    {
        Rate,
        Budget,
    }

    private static string QuotaMessage(QuotaLimit limit) =>
        limit == QuotaLimit.Rate
            ? ChatMessages.QuotaRate(QuotaWindowMinutes)
            : ChatMessages.QuotaBudget;

    private async Task AnswerAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        string question,
        DateTime reset,
        CancellationToken ct
    )
    {
        var context = await ThreadContextAsync(b, c, turn, reset, ct);
        var knowledge = await access.KnowledgeAsync(b, ct);
        if (await RecheckAsync(b, c, turn, checkReset: false, ct) is not null)
            return;
        await ReserveAsync(b, turn, ct);
        await GenerateAsync(b, c, turn, new SupporterInput(question, context, knowledge), ct);
    }

    /// <summary>The oldest pending turn whose thread has no running, unknown or undelivered work in front of it.</summary>
    private async Task<ChatTurn?> NextPendingTurnAsync(ChatBinding b, CancellationToken ct)
    {
        var candidates = await db.Set<ChatTurn>()
            .Where(x => x.BindingId == b.Id && x.Status == ChatTurnStatus.Pending)
            .OrderBy(x => x.MessageUtc)
            .ThenBy(x => x.MessageId)
            .Take(TurnBatchSize)
            .ToListAsync(ct);
        foreach (var candidate in candidates)
        {
            if (
                !await ThreadHasBlockingTurnAsync(b, candidate, ct)
                && !await ThreadHasUndeliveredReplyAsync(b, candidate, ct)
            )
                return candidate;
        }
        return null;
    }

    private Task<bool> ThreadHasBlockingTurnAsync(
        ChatBinding b,
        ChatTurn candidate,
        CancellationToken ct
    ) =>
        db.Set<ChatTurn>()
            .AnyAsync(
                x =>
                    x.BindingId == b.Id
                    && x.RootId == candidate.RootId
                    && x.Id != candidate.Id
                    && (
                        x.Status == ChatTurnStatus.Running
                        || x.Status == ChatTurnStatus.Unknown
                        || x.Status == ChatTurnStatus.DeadLetter
                    ),
                ct
            );

    private Task<bool> ThreadHasUndeliveredReplyAsync(
        ChatBinding b,
        ChatTurn candidate,
        CancellationToken ct
    ) =>
        db.Set<ChatReply>()
            .Join(db.Set<ChatTurn>(), r => r.TurnId, t => t.Id, (r, t) => new { r, t })
            .AnyAsync(
                x =>
                    x.t.BindingId == b.Id
                    && x.t.RootId == candidate.RootId
                    && x.r.Status != ChatDeliveryStatus.Delivered
                    && x.r.Status != ChatDeliveryStatus.Cancelled,
                ct
            );

    private async Task BlockAsync(
        ChatBinding b,
        ChatTurn turn,
        string errorCode,
        CancellationToken ct
    )
    {
        turn.Status = ChatTurnStatus.Blocked;
        turn.ErrorCode = errorCode;
        await store.SaveAsync(b, ct);
    }

    private async Task BlockWithReplyAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        string errorCode,
        string text,
        CancellationToken ct
    )
    {
        turn.Status = ChatTurnStatus.Blocked;
        turn.ErrorCode = errorCode;
        StageReply(b, c, turn, text);
        await store.SaveAsync(b, ct);
    }

    private async Task CompleteWithReplyAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        string text,
        CancellationToken ct
    )
    {
        turn.Status = ChatTurnStatus.Completed;
        StageReply(b, c, turn, text);
        await store.SaveAsync(b, ct);
    }

    /// <summary>Per-actor request window or the daily budget, counting each reservation at its larger of reserved and actual cost.</summary>
    private async Task<QuotaLimit?> ExceededQuotaAsync(ChatTurn turn, CancellationToken ct)
    {
        var day = Now.Date;
        var usage = await db.Set<ChatTurn>()
            .Where(x => x.BudgetUtc >= day && x.ReservedUsd > 0)
            .Select(x => new { x.ReservedUsd, x.CostUsd })
            .ToListAsync(ct);
        var count = await db.Set<ChatTurn>()
            .CountAsync(
                x =>
                    x.ActorId == turn.ActorId
                    && x.BudgetUtc >= Now.AddMinutes(-QuotaWindowMinutes)
                    && x.ReservedUsd > 0,
                ct
            );
        if (count >= _options.RequestsPerWindow)
            return QuotaLimit.Rate;
        var spent = usage.Sum(x => Math.Max(x.ReservedUsd, x.CostUsd ?? 0));
        return spent + _options.MaxTurnUsd > _options.DailyBudgetUsd ? QuotaLimit.Budget : null;
    }

    private async Task<IReadOnlyList<RocketMessage>> ThreadContextAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        DateTime reset,
        CancellationToken ct
    )
    {
        IReadOnlyList<RocketMessage> context = (
            await _channel.ThreadAsync(c, b.RoomId, turn.RootId, turn.MessageUtc, ct)
        )
            .Select(x => x.ToMessage())
            .ToArray();
        var allowed = (
            await db.Set<ChatGrant>()
                .AsNoTracking()
                .Where(x => x.BindingId == b.Id && x.Support)
                .Select(x => x.RocketUserId)
                .ToListAsync(ct)
        ).ToHashSet();
        var own = (
            await db.Set<ChatReply>()
                .Where(x => x.BindingId == b.Id && x.Status == ChatDeliveryStatus.Delivered)
                .Select(x => x.RocketId)
                .ToListAsync(ct)
        ).ToHashSet();
        return ChatText.Context(
            context
                .Where(x => allowed.Contains(x.ActorId) || own.Contains(x.Id))
                .Select(x => x with { Text = safety.Clean(x.Text) }),
            b.RoomId,
            turn.RootId,
            turn.MessageUtc,
            reset,
            _options.MaxContextMessages,
            Math.Max(1000, _options.MaxContextTokens / 3)
        );
    }

    /// <summary>
    /// Re-reads the binding fence, send pause, optional reset boundary and the actor's access, in that order.
    /// Null when the turn may continue; otherwise the block code to record.
    /// </summary>
    private async Task<string?> RecheckAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        bool checkReset,
        CancellationToken ct
    )
    {
        if (!await store.FreshAsync(b, ct) || b.SendPaused)
            return AccessRevokedOrReset;
        if (checkReset && turn.MessageUtc < await ResetUtcAsync(b, turn.RootId, ct))
            return BlockCode(AccessDenial.None, afterReset: true);
        var decision = await access.EvaluateAsync(
            b,
            c,
            turn.ActorId,
            turn.SubjectId,
            b.ProjectId.HasValue,
            ct
        );
        return decision.Grant is null ? BlockCode(decision.Denial, afterReset: false) : null;
    }

    private async Task ReserveAsync(ChatBinding b, ChatTurn turn, CancellationToken ct)
    {
        turn.Status = ChatTurnStatus.Running;
        turn.ReservedUsd = _options.MaxTurnUsd;
        turn.BudgetUtc = Now;
        audit.Append(
            new AuditRecord("chat.generate", "ChatTurn", turn.Id.ToString(), TenantId: b.TenantId)
        );
        await store.SaveAsync(b, ct); // reservation and Running are durable before the single provider invocation
    }

    private async Task GenerateAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        SupporterInput input,
        CancellationToken ct
    )
    {
        try
        {
            var answer = await responder.RespondAsync(input, ct);
            await CompleteGenerationAsync(b, c, turn, answer, ct);
        }
        catch (Exception ex)
            when (ex is not DbUpdateConcurrencyException && !ct.IsCancellationRequested)
        {
            await FailGenerationAsync(b, c, turn, ex, ct);
        }
    }

    private async Task CompleteGenerationAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        SupporterAnswer answer,
        CancellationToken ct
    )
    {
        turn.CostUsd = answer.CostUsd;
        turn.InputTokens = answer.InputTokens;
        turn.OutputTokens = answer.OutputTokens;
        turn.Model = answer.Model;
        turn.PromptHash = answer.PromptHash;
        if (await RecheckAsync(b, c, turn, checkReset: true, ct) is { } blockCode)
        {
            turn.Status = ChatTurnStatus.Blocked;
            turn.ErrorCode = blockCode;
        }
        else
        {
            turn.Status = ChatTurnStatus.Completed;
            StageReply(b, c, turn, safety.Clean(answer.Text));
        }
        if (answer.CostUsd > _options.MaxTurnUsd)
        {
            b.SendPaused = true;
            b.LastError = "chat.cost_overrun";
        }
        await store.SaveAsync(b, ct);
    }

    private async Task FailGenerationAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        Exception ex,
        CancellationToken ct
    )
    {
        turn.Status = ChatTurnStatus.Unknown;
        turn.ErrorCode =
            ex is ChatCliBackendUnavailableException ? "chat.cli_backend_unavailable"
            : ex is AiProviderException provider
                ? "chat.provider_" + provider.Failure.Kind.ToString().ToLowerInvariant()
            : "chat.provider_failed";
        b.LastError = turn.ErrorCode;
        StageReply(b, c, turn, ChatMessages.GenerationUnknown);
        await store.SaveAsync(b, ct);
        Failures.Add(1, ChannelTag(b));
    }
}
