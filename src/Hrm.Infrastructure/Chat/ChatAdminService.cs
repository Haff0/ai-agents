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

public sealed class ChatAdminException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
}

public sealed record ChatHealth(
    bool Enabled,
    bool CodeTasksEnabled,
    int Pending,
    int Unknown,
    int DeadLetter,
    string Backend = "http",
    IReadOnlyList<ChatChannelHealth>? Channels = null
);

/// <summary>Per-channel counters only: no secrets, no message text, no room or user ids.</summary>
public sealed record ChatChannelHealth(
    string Channel,
    bool Registered,
    int Bindings,
    int PausedBindings,
    int WithError,
    int Pending,
    int Unknown,
    int DeadLetter
);

/// <summary>One mapping of an HRM subject to a chat identity. A subject may have one per channel binding.</summary>
public sealed record ChatSubjectGrantInfo(
    Guid BindingId,
    string Channel,
    string ConnectionId,
    string ActorId,
    bool Support,
    bool ProjectRead,
    bool WorkCreate
);

public sealed record ChatBindingInfo(
    Guid Id,
    DateTime CreatedUtc,
    string ConnectionId,
    string RoomId,
    string RoomKind,
    Guid? ProjectId,
    bool ReceivePaused,
    bool SendPaused,
    bool Disconnected,
    DateTime CheckpointUtc,
    string? LastError,
    string Channel = ChatChannelKind.Rocket
);

public sealed record ChatGrantInfo(
    string RocketUserId,
    string SubjectId,
    bool Support,
    bool ProjectRead,
    bool WorkCreate
);

public sealed record ChatTurnInfo(
    Guid Id,
    DateTime CreatedUtc,
    string MessageId,
    string RootId,
    string ActorId,
    ChatTurnStatus Status,
    string? ErrorCode,
    decimal ReservedUsd,
    decimal? CostUsd,
    Guid? WorkRequestId
);

public sealed record ChatReplyInfo(
    Guid Id,
    int Part,
    string RocketId,
    ChatDeliveryStatus Status,
    int Attempts,
    string? ErrorCode
);

public sealed partial class ChatAdminService(
    AppDbContext db,
    ITenantContext tenant,
    IProjectAccess projects,
    IOptions<RocketChatOptions> options,
    IChatChannelRegistry channels,
    TimeProvider time,
    IAuditLog audit,
    IOptions<AiConnectionsOptions> connections
)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private bool ValidId(string channel, string? id) =>
        channels.Find(channel)?.ValidId(id) ?? false;

    private Guid RequireAdmin() =>
        !tenant.IsSystem
        && tenant.TenantId is { } id
        && tenant.Scopes.Contains("admin", StringComparer.Ordinal)
            ? id
            : throw new ChatAdminException(403, "chat.admin_required");

    private async Task<ChatBinding> BindingAsync(Guid id, CancellationToken ct)
    {
        RequireAdmin();
        var b =
            await db.Set<ChatBinding>().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new ChatAdminException(404, "chat.binding_not_found");
        if (
            b.ProjectId is { } project
            && !(await projects.CheckAsync(project, ProjectPermission.Configure, ct)).IsAllowed
        )
            throw new ChatAdminException(403, "chat.project_owner_required");
        return b;
    }

    private async Task SaveAsync(ChatBinding b, string action, CancellationToken ct)
    {
        b.Version++;
        audit.Append(
            new AuditRecord(
                "chat." + action,
                "ChatBinding",
                b.Id.ToString(),
                Metadata: new Dictionary<string, object?> { { "channel", b.Channel } },
                TenantId: b.TenantId
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ChatAdminException(409, "chat.concurrent_change");
        }
        catch (DbUpdateException)
        {
            throw new ChatAdminException(409, "chat.binding_conflict");
        }
    }

    public static ChatBindingInfo Info(ChatBinding b) =>
        new(
            b.Id,
            b.CreatedUtc,
            b.ConnectionId,
            b.RoomId,
            b.RoomKind,
            b.ProjectId,
            b.ReceivePaused,
            b.SendPaused,
            b.Disconnected,
            b.CheckpointUtc,
            b.LastError,
            b.Channel
        );
}

public sealed record ChatChannelControlResult(int Updated);
