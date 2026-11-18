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
    public async Task<ChatHealth> HealthAsync(CancellationToken ct)
    {
        RequireAdmin();
        return new(
            options.Value.Enabled,
            options.Value.PilotAccepted && options.Value.CodeTasksEnabled,
            await db.Set<ChatTurn>().CountAsync(x => x.Status == ChatTurnStatus.Pending, ct),
            await db.Set<ChatTurn>().CountAsync(x => x.Status == ChatTurnStatus.Unknown, ct)
                + await db.Set<ChatReply>()
                    .CountAsync(x => x.Status == ChatDeliveryStatus.Unknown, ct),
            await db.Set<ChatTurn>().CountAsync(x => x.Status == ChatTurnStatus.DeadLetter, ct)
                + await db.Set<ChatReply>()
                    .CountAsync(x => x.Status == ChatDeliveryStatus.DeadLetter, ct),
            connections.Value.Connections.TryGetValue(
                options.Value.AiConnection,
                out var connection
            )
            && connection.Kind == AiConnectionKind.Cli
                ? "cli"
                : "http",
            await ChannelHealthAsync(ct)
        );
    }

    private async Task<IReadOnlyList<ChatChannelHealth>> ChannelHealthAsync(CancellationToken ct)
    {
        var bindings = await db.Set<ChatBinding>()
            .AsNoTracking()
            .Select(x => new
            {
                x.Id,
                x.Channel,
                x.ReceivePaused,
                x.SendPaused,
                x.Disconnected,
                x.LastError,
            })
            .ToListAsync(ct);
        var turns = await db.Set<ChatTurn>()
            .AsNoTracking()
            .Where(x =>
                x.Status == ChatTurnStatus.Pending
                || x.Status == ChatTurnStatus.Unknown
                || x.Status == ChatTurnStatus.DeadLetter
            )
            .Select(x => new { x.BindingId, x.Status })
            .ToListAsync(ct);
        var replies = await db.Set<ChatReply>()
            .AsNoTracking()
            .Where(x =>
                x.Status == ChatDeliveryStatus.Unknown || x.Status == ChatDeliveryStatus.DeadLetter
            )
            .Select(x => new { x.BindingId, x.Status })
            .ToListAsync(ct);
        var kinds = channels
            .All.Select(x => x.Kind)
            .Concat(bindings.Select(x => x.Channel))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        return kinds
            .Select(kind =>
            {
                var own = bindings.Where(x => x.Channel == kind).ToList();
                var ids = own.Select(x => x.Id).ToHashSet();
                return new ChatChannelHealth(
                    kind,
                    channels.Find(kind) is not null,
                    own.Count,
                    own.Count(x => !x.Disconnected && x.ReceivePaused && x.SendPaused),
                    own.Count(x => x.LastError != null),
                    turns.Count(x =>
                        ids.Contains(x.BindingId) && x.Status == ChatTurnStatus.Pending
                    ),
                    turns.Count(x =>
                        ids.Contains(x.BindingId) && x.Status == ChatTurnStatus.Unknown
                    )
                        + replies.Count(x =>
                            ids.Contains(x.BindingId) && x.Status == ChatDeliveryStatus.Unknown
                        ),
                    turns.Count(x =>
                        ids.Contains(x.BindingId) && x.Status == ChatTurnStatus.DeadLetter
                    )
                        + replies.Count(x =>
                            ids.Contains(x.BindingId) && x.Status == ChatDeliveryStatus.DeadLetter
                        )
                );
            })
            .ToArray();
    }

    /// <summary>Pause or resume every connected binding of one channel without touching the others.</summary>
    public async Task<int> ControlChannelAsync(
        string channel,
        bool receivePaused,
        bool sendPaused,
        CancellationToken ct
    )
    {
        RequireAdmin();
        if (!ChatChannelKind.IsKnown(channel))
            throw new ChatAdminException(400, "chat.channel_unavailable");
        var rows = await db.Set<ChatBinding>()
            .Where(x => x.Channel == channel && !x.Disconnected)
            .ToListAsync(ct);
        foreach (var b in rows)
        {
            b.ReceivePaused = receivePaused;
            b.SendPaused = sendPaused;
            b.NextPollUtc = Now;
            b.Version++;
            audit.Append(
                new AuditRecord(
                    "chat.channel_control",
                    "ChatBinding",
                    b.Id.ToString(),
                    Metadata: new Dictionary<string, object?> { { "channel", channel } },
                    TenantId: b.TenantId
                )
            );
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ChatAdminException(409, "chat.concurrent_change");
        }
        return rows.Count;
    }
}
