using Hrm.Application.Abstractions.Chat;
using Hrm.Domain.Chat;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Chat;

/// <summary>Why <see cref="ChatAccess.EvaluateAsync"/> refused. Only <see cref="AudienceNotMapped"/> is safe to tell the user.</summary>
public enum AccessDenial
{
    None,
    ChannelUnavailable,
    NotInRoom,
    NoGrant,
    AudienceNotMapped,
}

public readonly record struct AccessDecision(ChatGrant? Grant, AccessDenial Denial)
{
    public static AccessDecision Allow(ChatGrant grant) => new(grant, AccessDenial.None);

    public static AccessDecision Deny(AccessDenial denial) => new(null, denial);
}

public sealed class ChatAccess(AppDbContext db, IChatChannelRegistry channels)
{
    public async Task<ChatGrant?> CheckAsync(
        ChatBinding binding,
        ChatConnectionInfo connection,
        string actor,
        string subject,
        bool projectData,
        CancellationToken ct
    ) => (await EvaluateAsync(binding, connection, actor, subject, projectData, ct)).Grant;

    public async Task<AccessDecision> EvaluateAsync(
        ChatBinding binding,
        ChatConnectionInfo connection,
        string actor,
        string subject,
        bool projectData,
        CancellationToken ct
    )
    {
        if (channels.Find(binding.Channel) is not { } channel)
            return AccessDecision.Deny(AccessDenial.ChannelUnavailable);
        var members = await channel.MembersAsync(connection, binding.RoomId, binding.RoomKind, ct);
        if (
            !members.Contains(actor, StringComparer.Ordinal)
            || !members.Contains(connection.BotUserId, StringComparer.Ordinal)
        )
            return AccessDecision.Deny(AccessDenial.NotInRoom);
        var grants = await db.Set<ChatGrant>()
            .AsNoTracking()
            .Where(x => x.BindingId == binding.Id)
            .ToListAsync(ct);
        var grant = grants.SingleOrDefault(x =>
            x.RocketUserId == actor && x.Support && x.SubjectId == subject
        );
        if (grant is null)
            return AccessDecision.Deny(AccessDenial.NoGrant);
        if (projectData && binding.ProjectId is { } project)
        {
            // Every audience member, including the personal-PAT owner, needs an explicit HRM mapping.
            foreach (var member in members)
            {
                var audience = grants.SingleOrDefault(x =>
                    x.RocketUserId == member && x.Support && x.ProjectRead
                );
                if (
                    audience is null
                    || !await db
                        .ProjectMembers.AsNoTracking()
                        .AnyAsync(
                            x => x.ProjectId == project && x.SubjectId == audience.SubjectId,
                            ct
                        )
                )
                    return AccessDecision.Deny(AccessDenial.AudienceNotMapped);
            }
        }
        return AccessDecision.Allow(grant);
    }

    public async Task<string?> KnowledgeAsync(ChatBinding binding, CancellationToken ct)
    {
        if (binding.ProjectId is not { } project)
            return null;
        var notes = await db
            .ProjectMemoryNotes.AsNoTracking()
            .Where(x => x.ProjectId == project && x.Status == "approved")
            .OrderByDescending(x => x.UpdatedUtc)
            .ThenBy(x => x.Id)
            .Take(3)
            .ToListAsync(ct);
        return string.Join(
            "\n",
            notes.Select(x => $"Source project-memory:{x.Id:N} revision:{x.Revision}: {x.Text}")
        );
    }

    public async Task<bool> MayCreateAsync(
        ChatBinding binding,
        ChatGrant grant,
        CancellationToken ct
    ) =>
        grant.WorkCreate
        && grant.ProjectRead
        && binding.ProjectId is { } project
        && await db
            .ProjectMembers.AsNoTracking()
            .AnyAsync(
                x =>
                    x.ProjectId == project
                    && x.SubjectId == grant.SubjectId
                    && x.Role >= ProjectRole.Maintainer,
                ct
            );
}
