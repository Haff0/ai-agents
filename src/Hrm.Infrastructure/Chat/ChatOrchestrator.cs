using System.Diagnostics.Metrics;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Chat;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

public sealed partial class ChatOrchestrator(
    AppDbContext db,
    ChatStore store,
    ChatContentProtector cipher,
    ChatSafety safety,
    ChatAccess access,
    IChatChannelRegistry channels,
    ISupporterResponder responder,
    IOptions<RocketChatOptions> settings,
    TimeProvider time,
    IAuditLog audit,
    CreateWorkRequestHandler workRequests,
    ITenantContextAccessor tenant,
    WorkRequestLinks links,
    ICostBrakeGate brake
)
{
    private readonly RocketChatOptions _options = settings.Value;
    private static readonly Meter Meter = new("Hrm.Chat");
    private static readonly Counter<long> Accepted = Meter.CreateCounter<long>("hrm.chat.accepted");
    private static readonly Counter<long> Failures = Meter.CreateCounter<long>("hrm.chat.failures");
    private static readonly Histogram<double> Lag = Meter.CreateHistogram<double>(
        "hrm.chat.lag",
        "s"
    );
    private IChatChannel _channel = null!;
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private static string Marker(ChatReply reply) => "haff" + reply.Id.ToString("N");

    private static KeyValuePair<string, object?> ChannelTag(ChatBinding b) =>
        new("channel", b.Channel);

    private static bool IsChannelError(string? code) =>
        code is not null
        && ChatChannelKind.All.Any(k => code.StartsWith(k + ".", StringComparison.Ordinal));

    public async Task MaintainAsync(Guid bindingId, CancellationToken ct)
    {
        var binding = await db.Set<ChatBinding>().SingleOrDefaultAsync(x => x.Id == bindingId, ct);
        if (
            binding is null
            || !await store.ClaimAsync(binding.TenantId, Guid.NewGuid().ToString("N"), ct)
        )
            return;
        try
        {
            await PurgeAsync(binding, ct);
        }
        finally
        {
            db.ChangeTracker.Clear();
            await store.ReleaseAsync(ct);
        }
    }

    private async Task<DateTime> ResetUtcAsync(ChatBinding b, string root, CancellationToken ct) =>
        await db.Set<ChatConversation>()
            .Where(x => x.BindingId == b.Id && x.RootId == root)
            .Select(x => (DateTime?)x.ResetUtc)
            .SingleOrDefaultAsync(ct)
        ?? b.CreatedUtc;

    private async Task RecoverAsync(ChatBinding b, CancellationToken ct)
    {
        foreach (
            var turn in await db.Set<ChatTurn>()
                .Where(x => x.BindingId == b.Id && x.Status == ChatTurnStatus.Running)
                .ToListAsync(ct)
        )
        {
            turn.Status = ChatTurnStatus.Unknown;
            turn.ErrorCode = "chat.interrupted_generation";
        }
        foreach (
            var reply in await db.Set<ChatReply>()
                .Where(x => x.BindingId == b.Id && x.Status == ChatDeliveryStatus.Sending)
                .ToListAsync(ct)
        )
        {
            reply.Status = ChatDeliveryStatus.Unknown;
            reply.ErrorCode = "chat.interrupted_send";
        }
        await store.SaveAsync(b, ct);
    }

    private async Task VerifyRlsAsync(CancellationToken ct)
    {
        if (!db.Database.IsNpgsql())
            return;
        var ready = await db
            .Database.SqlQueryRaw<int>(
                """
                SELECT count(*)::int AS "Value" FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                WHERE n.nspname=current_schema() AND c.relname IN ('ChatBindings','ChatGrants','ChatConversations','ChatTurns','ChatReplies','ChatTenantLeases')
                AND c.relrowsecurity AND c.relforcerowsecurity AND EXISTS (SELECT 1 FROM pg_policies p
                WHERE p.schemaname=n.nspname AND p.tablename=c.relname AND p.policyname='hrm_tenant_isolation')
                """
            )
            .SingleAsync(ct);
        if (ready != 6)
            throw new ChatTransportException("chat.rls_required");
    }
}
