using System.Text.Json;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Chat;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Domain.Chat;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Chat;

public sealed partial class ChatOrchestrator
{
    private const string WorkCommandName = "/work";
    private const string ConfirmCommandName = "/confirm";
    private const int ProposalLifetimeMinutes = 15;
    private const int ProposalCodeLength = 8;
    private const int WorkTitleDescriptionChars = 120;

    /// <summary>Status reports use reply parts from here up so they never collide with the 0-based parts of an answer.</summary>
    private const int ReportPartBase = 1000;

    private sealed record WorkProposal(
        Guid ProjectId,
        string RepoUrl,
        string Branch,
        string Description
    );

    private sealed record WorkCommand(bool Propose, string Argument);

    private static WorkCommand? ParseWorkCommand(string question)
    {
        if (IsCommand(question, WorkCommandName, out var description))
            return new WorkCommand(true, description);
        if (IsCommand(question, ConfirmCommandName, out var code))
            return new WorkCommand(false, code);
        return null;
    }

    /// <summary>True for the bare command or the command followed by a space; the argument is the trimmed rest.</summary>
    private static bool IsCommand(string question, string name, out string argument)
    {
        argument = "";
        if (question.Equals(name, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!question.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase))
            return false;
        argument = question[(name.Length + 1)..].Trim();
        return true;
    }

    private async Task<bool> HandleWorkAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        ChatGrant grant,
        string question,
        CancellationToken ct
    )
    {
        if (ParseWorkCommand(question) is not { } command)
            return false;
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var response = await WorkResponseAsync(b, turn, grant, command, ct);
        turn.Status = ChatTurnStatus.Completed;
        StageReply(b, c, turn, response);
        await store.SaveAsync(b, ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return true;
    }

    private async Task<string> WorkResponseAsync(
        ChatBinding b,
        ChatTurn turn,
        ChatGrant grant,
        WorkCommand command,
        CancellationToken ct
    )
    {
        if (!_options.PilotAccepted || !_options.CodeTasksEnabled)
            return ChatMessages.WorkOff;
        if (b.ProjectId is null)
            return ChatMessages.WorkNoProject;
        if (!await access.MayCreateAsync(b, grant, ct))
            return ChatMessages.WorkNoPermission;
        return command.Propose
            ? await ProposeAsync(b, turn, command.Argument, ct)
            : await ConfirmAsync(b, turn, grant, command.Argument, ct);
    }

    private async Task<string> ProposeAsync(
        ChatBinding b,
        ChatTurn turn,
        string description,
        CancellationToken ct
    )
    {
        if (description.Length == 0)
            return ChatMessages.WorkUsage;
        var project = await db.Projects.SingleAsync(x => x.Id == b.ProjectId, ct);
        if (string.IsNullOrWhiteSpace(project.RepoUrl))
            return ChatMessages.WorkNoRepo;
        var proposal = new WorkProposal(
            project.Id,
            project.RepoUrl,
            project.DefaultBranch ?? "main",
            description
        );
        turn.IsProposal = true;
        turn.ConfirmationExpiresUtc = Now.AddMinutes(ProposalLifetimeMinutes);
        turn.ProtectedText = cipher.Protect(
            JsonSerializer.Serialize(proposal),
            b.TenantId,
            b.Id,
            turn.Id
        );
        return ChatMessages.Proposal(
            project.Name,
            project.RepoUrl,
            proposal.Branch,
            description,
            turn.Id.ToString("N")[..ProposalCodeLength],
            ProposalLifetimeMinutes
        );
    }

    private async Task<string> ConfirmAsync(
        ChatBinding b,
        ChatTurn turn,
        ChatGrant grant,
        string code,
        CancellationToken ct
    )
    {
        if (!TryReadProposalCode(code, out var prefix))
            return ChatMessages.ConfirmBadCode;
        var proposal = await FindProposalAsync(b, turn, prefix, ct);
        if (proposal is null)
            return ChatMessages.ConfirmNotFound;
        if (proposal.ProtectedText is null || proposal.ConfirmationExpiresUtc < Now)
            return ChatMessages.ConfirmExpired(ProposalLifetimeMinutes);
        var snapshot = JsonSerializer.Deserialize<WorkProposal>(
            cipher.Unprotect(proposal.ProtectedText, b.TenantId, b.Id, proposal.Id)
        )!;
        var project = await db.Projects.SingleAsync(x => x.Id == b.ProjectId, ct);
        if (IsProjectChanged(snapshot, project))
            return ChatMessages.ConfirmChanged;
        return await CreateWorkRequestAsync(b, turn, grant, proposal, snapshot, ct);
    }

    /// <summary>Accepts the short code shown in the proposal (hex prefix of the id) or the full id; yields the lowercase "N" prefix.</summary>
    private static bool TryReadProposalCode(string code, out string prefix)
    {
        prefix = "";
        if (Guid.TryParse(code, out var full))
            prefix = full.ToString("N");
        else if (code.Length == ProposalCodeLength && code.All(Uri.IsHexDigit))
            prefix = code.ToLowerInvariant();
        return prefix.Length > 0;
    }

    /// <summary>
    /// The caller's own proposal in this thread whose id starts with the code. The candidate set is one person's
    /// proposals in one thread, so matching in memory is cheap; an ambiguous prefix matches nothing.
    /// </summary>
    private async Task<ChatTurn?> FindProposalAsync(
        ChatBinding b,
        ChatTurn turn,
        string prefix,
        CancellationToken ct
    )
    {
        var own = await db.Set<ChatTurn>()
            .Where(x =>
                x.BindingId == b.Id
                && x.RootId == turn.RootId
                && x.ActorId == turn.ActorId
                && x.SubjectId == turn.SubjectId
                && x.IsProposal
            )
            .ToListAsync(ct);
        var matches = own.Where(x =>
                x.Id.ToString("N").StartsWith(prefix, StringComparison.Ordinal)
            )
            .Take(2)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static bool IsProjectChanged(WorkProposal snapshot, Project project) =>
        snapshot.ProjectId != project.Id
        || snapshot.RepoUrl != project.RepoUrl
        || snapshot.Branch != (project.DefaultBranch ?? "main");

    private async Task<string> CreateWorkRequestAsync(
        ChatBinding b,
        ChatTurn turn,
        ChatGrant grant,
        ChatTurn proposal,
        WorkProposal snapshot,
        CancellationToken ct
    )
    {
        // Actor's explicit project role checked above; PAT never grants HRM execution rights.
        tenant.SetTenant(b.TenantId, grant.SubjectId, [ApiScopes.WorkWrite, ApiScopes.WorkRead]);
        try
        {
            store.Fence(b); // Binding/grant changes conflict with the WorkRequest transaction itself.
            var key = "haff:" + proposal.Id.ToString("N");
            var summary = snapshot.Description[
                ..Math.Min(WorkTitleDescriptionChars, snapshot.Description.Length)
            ];
            var id = await workRequests.HandleAsync(
                new CreateWorkRequestCommand(
                    ChatMessages.TitlePrefix + summary,
                    snapshot.Description,
                    snapshot.RepoUrl,
                    snapshot.Branch,
                    "implement",
                    key,
                    snapshot.ProjectId,
                    TriggerSource: RunTriggerSources.Chat
                ),
                key,
                ct
            );
            proposal.WorkRequestId = id;
            proposal.WorkStatus = "Created";
            turn.WorkRequestId = id;
            return ChatMessages.WorkCreated(summary, links.PageUrl(id));
        }
        finally
        {
            tenant.SetTenant(b.TenantId, "haff-worker");
        }
    }

    private async Task ReportWorkAsync(ChatBinding b, ChatConnectionInfo c, CancellationToken ct)
    {
        var proposals = await db.Set<ChatTurn>()
            .Where(x => x.BindingId == b.Id && x.IsProposal && x.WorkRequestId != null)
            .Take(TurnBatchSize)
            .ToListAsync(ct);
        foreach (var turn in proposals)
        {
            if (await TryReportWorkStatusAsync(b, c, turn, ct))
                return;
        }
    }

    /// <summary>
    /// Records a work request's new status and, for states the user needs to know about, stages one message;
    /// true when a message was staged. In-between states are recorded without a message so the next
    /// proposal is still checked in the same cycle.
    /// </summary>
    private async Task<bool> TryReportWorkStatusAsync(
        ChatBinding b,
        ChatConnectionInfo c,
        ChatTurn turn,
        CancellationToken ct
    )
    {
        if (
            !await store.FreshAsync(b, ct)
            || b.SendPaused
            || await access.CheckAsync(b, c, turn.ActorId, turn.SubjectId, true, ct) is null
        )
            return false;
        var work = await db
            .WorkRequests.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == turn.WorkRequestId && x.ProjectId == b.ProjectId,
                ct
            );
        if (work is null || turn.WorkStatus == work.Status.ToString())
            return false;
        turn.WorkStatus = work.Status.ToString();
        var text = ChatMessages.WorkStatusChanged(
            work.Status,
            work.Title,
            work.PullRequestUrl,
            links.PageUrl(work.Id)
        );
        if (text is not null)
            StageReply(b, c, turn, text, await NextReportPartAsync(turn, ct));
        await store.SaveAsync(b, ct);
        return text is not null;
    }

    private async Task<int> NextReportPartAsync(ChatTurn turn, CancellationToken ct) =>
        ReportPartBase
        + await db.Set<ChatReply>()
            .CountAsync(
                x => x.TurnId == turn.Id && x.Part >= ReportPartBase && x.Part < NoticePartBase,
                ct
            );
}
