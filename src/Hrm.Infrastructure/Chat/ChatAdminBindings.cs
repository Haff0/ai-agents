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
    /// <summary>All chat identities mapped to one HRM subject, across channels. Revoking one binding leaves the rest.</summary>
    public async Task<IReadOnlyList<ChatSubjectGrantInfo>> SubjectGrantsAsync(
        string subject,
        CancellationToken ct
    )
    {
        RequireAdmin();
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 200)
            throw new ChatAdminException(400, "chat.invalid_grant");
        return await db.Set<ChatGrant>()
            .AsNoTracking()
            .Where(g => g.SubjectId == subject)
            .Join(
                db.Set<ChatBinding>().Where(b => !b.Disconnected),
                g => g.BindingId,
                b => b.Id,
                (g, b) =>
                    new ChatSubjectGrantInfo(
                        b.Id,
                        b.Channel,
                        b.ConnectionId,
                        g.RocketUserId,
                        g.Support,
                        g.ProjectRead,
                        g.WorkCreate
                    )
            )
            .OrderBy(x => x.Channel)
            .ThenBy(x => x.ConnectionId)
            .ToArrayAsync(ct);
    }

    public async Task<IReadOnlyList<ChatBindingInfo>> ListAsync(
        CursorPosition page,
        string? channel,
        CancellationToken ct
    )
    {
        RequireAdmin();
        return (
            await db.Set<ChatBinding>()
                .AsNoTracking()
                .Where(x => channel == null || x.Channel == channel)
                .Seek(page)
                .ToListAsync(ct)
        )
            .Select(Info)
            .ToArray();
    }

    public async Task<ChatBindingInfo> GetAsync(Guid id, CancellationToken ct) =>
        Info(await BindingAsync(id, ct));

    public async Task<ChatBindingInfo> CreateAsync(
        string connection,
        string room,
        string kind,
        Guid? project,
        CancellationToken ct,
        string channelKind = ChatChannelKind.Rocket
    )
    {
        var tenantId = RequireAdmin();
        var channel = channels.Find(channelKind);
        if (channel is null)
            throw new ChatAdminException(400, "chat.channel_unavailable");
        var configured = channel.Connections.SingleOrDefault(x => x.Id == connection);
        if (
            configured is null
            || configured.TenantId != tenantId
            || !configured.RoomIds.Contains(room, StringComparer.Ordinal)
            || !channel.ValidId(room)
            || kind is not ("c" or "p")
        )
            throw new ChatAdminException(400, "chat.room_not_configured");
        if (
            project is { } pid
            && !(await projects.CheckAsync(pid, ProjectPermission.Configure, ct)).IsAllowed
        )
            throw new ChatAdminException(403, "chat.project_owner_required");
        if (
            await db.Set<ChatBinding>()
                .AnyAsync(
                    x =>
                        x.Channel == channelKind
                        && x.ConnectionId == connection
                        && x.RoomId == room,
                    ct
                )
        )
            throw new ChatAdminException(409, "chat.binding_exists");
        var b = new ChatBinding
        {
            TenantId = tenantId,
            Channel = channelKind,
            ConnectionId = connection,
            RoomId = room,
            RoomKind = kind,
            ProjectId = project,
            CreatedUtc = Now,
            AcceptAfterUtc = Now,
            CheckpointUtc = Now,
            NextPollUtc = Now,
        };
        db.Add(b);
        await SaveAsync(b, "create", ct);
        return Info(b);
    }

    public async Task<ChatBindingInfo> ControlAsync(
        Guid id,
        bool receivePaused,
        bool sendPaused,
        CancellationToken ct
    )
    {
        var b = await BindingAsync(id, ct);
        if (b.Disconnected)
            throw new ChatAdminException(409, "chat.disconnected");
        b.ReceivePaused = receivePaused;
        b.SendPaused = sendPaused;
        b.LastError = null;
        b.Failures = 0;
        b.NextPollUtc = Now;
        await SaveAsync(b, "control", ct);
        return Info(b);
    }

    public async Task<ChatBindingInfo> ReconnectAsync(Guid id, CancellationToken ct)
    {
        var b = await BindingAsync(id, ct);
        if (!b.Disconnected)
            throw new ChatAdminException(409, "chat.already_connected");
        b.Disconnected = false;
        b.ReceivePaused = true;
        b.SendPaused = true;
        b.CheckpointUtc = Now;
        b.AcceptAfterUtc = Now;
        b.NextPollUtc = Now;
        b.LastError = null;
        await SaveAsync(b, "reconnect", ct);
        return Info(b);
    }

    public async Task DisconnectAsync(Guid id, CancellationToken ct)
    {
        var b = await BindingAsync(id, ct);
        b.Disconnected = true;
        b.ReceivePaused = true;
        b.SendPaused = true;
        db.RemoveRange(await db.Set<ChatGrant>().Where(x => x.BindingId == id).ToListAsync(ct));
        foreach (var t in await db.Set<ChatTurn>().Where(x => x.BindingId == id).ToListAsync(ct))
        {
            t.ProtectedText = null;
            t.Status = ChatTurnStatus.Blocked;
            t.ErrorCode = "chat.disconnected";
        }
        foreach (var r in await db.Set<ChatReply>().Where(x => x.BindingId == id).ToListAsync(ct))
        {
            r.ProtectedText = null;
            if (r.Status != ChatDeliveryStatus.Delivered)
                r.Status = ChatDeliveryStatus.Cancelled;
        }
        await SaveAsync(b, "disconnect", ct);
    }
}
