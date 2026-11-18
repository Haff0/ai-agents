using Hrm.Application.Abstractions.Chat;
using Hrm.Domain.Chat;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Chat;

public sealed partial class ChatOrchestrator
{
    private const int CycleDeadlineSlackSeconds = 120;
    private const int ChannelUnavailableRetryMinutes = 1;
    private const int ReleaseTimeoutSeconds = 5;
    private const int MaxBackoffExponent = 8;
    private const double BackoffJitterSeconds = 3;
    private const double MinCycleBackoffSeconds = 5;
    private const double MaxBackoffSeconds = 3600;

    public async Task<bool> RunAsync(Guid bindingId, CancellationToken ct)
    {
        if (!_options.Enabled)
            return false;
        var binding = await db.Set<ChatBinding>().SingleOrDefaultAsync(x => x.Id == bindingId, ct);
        if (binding is null || binding.Disconnected || binding.NextPollUtc > Now)
            return false;
        var channel = channels.Find(binding.Channel);
        if (channel is null)
        {
            await MarkChannelUnavailableAsync(binding, ct);
            return false;
        }
        if (FindConnection(channel, binding) is not { } connection)
            return false;
        channel.RequireProfile(connection);
        _channel = channel;
        if (!await store.ClaimAsync(binding.TenantId, Guid.NewGuid().ToString("N"), ct))
            return false;
        try
        {
            return await RunCycleAsync(binding, channel, connection, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
            when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await RecordCycleFailureAsync(binding, ex, ct);
            return false;
        }
        finally
        {
            await ReleaseLeaseAsync();
        }
    }

    /// <summary>Unregistered or disabled channel: never run, and say why instead of silently skipping.</summary>
    private async Task MarkChannelUnavailableAsync(ChatBinding binding, CancellationToken ct)
    {
        binding.LastError = "chat.channel_unavailable";
        binding.NextPollUtc = Now.AddMinutes(ChannelUnavailableRetryMinutes);
        await db.SaveChangesAsync(ct);
    }

    private static ChatConnectionInfo? FindConnection(IChatChannel channel, ChatBinding binding)
    {
        var connection = channel.Connections.SingleOrDefault(x => x.Id == binding.ConnectionId);
        return
            connection is not null
            && connection.TenantId == binding.TenantId
            && connection.RoomIds.Contains(binding.RoomId, StringComparer.Ordinal)
            ? connection
            : null;
    }

    private async Task<bool> RunCycleAsync(
        ChatBinding binding,
        IChatChannel channel,
        ChatConnectionInfo connection,
        CancellationToken ct
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(
            TimeSpan.FromSeconds(_options.TimeoutSeconds + CycleDeadlineSlackSeconds)
        );
        var token = deadline.Token;
        await VerifyRlsAsync(token);
        if (!await store.FreshAsync(binding, token))
            return false;
        await RecoverAsync(binding, token);
        await PurgeAsync(binding, token);
        connection = connection with
        {
            BotUserId = await channel.VerifyIdentityAsync(connection, token),
        };
        if (
            !binding.ReceivePaused
            && channel.Capabilities.SupportsPull
            && connection.Transport == ChatTransport.Pull
        )
            await ReceiveAsync(binding, connection, token);
        if (!binding.SendPaused)
        {
            await ProcessTurnAsync(binding, connection, token);
            await ReportWorkAsync(binding, connection, token);
            await NotifyBlockedTurnsAsync(binding, connection, token);
            await DispatchAsync(binding, connection, token);
        }
        await ScheduleNextPollAsync(binding, token);
        return true;
    }

    private async Task ScheduleNextPollAsync(ChatBinding binding, CancellationToken ct)
    {
        binding.NextPollUtc = Now.AddSeconds(_options.PollSeconds);
        binding.Failures = 0;
        if (!(binding.ReceivePaused && binding.SendPaused) && IsChannelError(binding.LastError))
            binding.LastError = null;
        await store.SaveAsync(binding, ct);
    }

    /// <summary>Records the failure and backoff on a fresh copy of the binding.</summary>
    private async Task RecordCycleFailureAsync(
        ChatBinding binding,
        Exception ex,
        CancellationToken ct
    )
    {
        // A failed call may have left tracked partial work. Never flush it while recording backoff.
        db.ChangeTracker.Clear();
        var current = await db.Set<ChatBinding>().SingleOrDefaultAsync(x => x.Id == binding.Id, ct);
        if (current is not null)
        {
            ApplyCycleFailure(current, ex);
            try
            {
                await store.SaveAsync(current, ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
            }
        }
        Failures.Add(1, ChannelTag(binding));
    }

    private void ApplyCycleFailure(ChatBinding current, Exception ex)
    {
        var transport = ex as ChatTransportException;
        current.Failures++;
        current.LastError = transport?.Code ?? "chat.cycle_failed";
        current.NextPollUtc = Now.AddSeconds(
            BackoffSeconds(
                transport?.RetryAfter?.TotalSeconds,
                current.Failures,
                MinCycleBackoffSeconds
            )
        );
        if (transport is { Status: 401 or 403 })
        {
            current.ReceivePaused = true;
            current.SendPaused = true;
        }
    }

    /// <summary>Server-provided retry delay if any, else exponential with jitter; always within the given floor and the shared ceiling.</summary>
    private static double BackoffSeconds(
        double? retryAfterSeconds,
        int attempt,
        double minSeconds
    ) =>
        Math.Clamp(
            retryAfterSeconds
                ?? Math.Pow(2, Math.Min(MaxBackoffExponent, attempt))
                    + Random.Shared.NextDouble() * BackoffJitterSeconds,
            minSeconds,
            MaxBackoffSeconds
        );

    /// <summary>Release in a fresh, bounded scope of database work, never commit partial turn state after cancellation.</summary>
    private async Task ReleaseLeaseAsync()
    {
        db.ChangeTracker.Clear();
        using var release = new CancellationTokenSource(
            TimeSpan.FromSeconds(ReleaseTimeoutSeconds)
        );
        try
        {
            await store.ReleaseAsync(release.Token);
        }
        catch (Exception)
        { /* Lease expires; no raw body/exception log. */
        }
    }
}
