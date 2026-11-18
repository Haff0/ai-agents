using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Observability;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Providers;

/// <summary>Retries whole, accounted attempts; caller owns workspace restoration before throwing a provider failure.</summary>
public sealed class ProviderResilience(
    ProviderPolicyRegistry policies,
    IProviderFallbackRouter fallback,
    TimeProvider time,
    ILogger<ProviderResilience> logger
) : IProviderResilience
{
    private static readonly System.Diagnostics.Metrics.Counter<long> Retries =
        HrmTelemetry.Meter.CreateCounter<long>("hrm_provider_retries");
    private static readonly System.Diagnostics.Metrics.Counter<long> Fallbacks =
        HrmTelemetry.Meter.CreateCounter<long>("hrm_provider_fallbacks");

    public IDisposable BeginOperation() => ProviderWaitBudget.Begin(TimeSpan.FromMinutes(30));

    /// <summary>Trạng thái của một lần thực thi có phục hồi: quyết định gốc, quyết định hiện tại, ngân sách chờ, các provider đã thử và số lần thử lại.</summary>
    private sealed class Attempts(
        RoutingDecision primary,
        ProviderWaitBudget budget,
        Func<ProviderWait, CancellationToken, Task>? onWait
    )
    {
        public RoutingDecision Primary { get; } = primary;
        public RoutingDecision Decision { get; set; } = primary;
        public ProviderWaitBudget Budget { get; } = budget;
        public Func<ProviderWait, CancellationToken, Task>? OnWait { get; } = onWait;
        public HashSet<string> Visited { get; } =
            new(StringComparer.Ordinal)
            {
                ProviderFallbackRouter.Identity(primary.Cli, primary.Model),
            };
        public int Retries { get; set; }
    }

    public async Task<T> ExecuteAsync<T>(
        string role,
        RoutingDecision decision,
        Func<RoutingDecision, CancellationToken, Task<T>> attempt,
        Func<ProviderWait, CancellationToken, Task>? onWait,
        CancellationToken ct
    )
    {
        var window = TimeSpan.FromSeconds(
            Math.Min(1800, policies.Get(decision.Cli).MaxWaitSeconds)
        );
        using var waitScope = ProviderWaitBudget.Begin(window);
        var state = new Attempts(decision, ProviderWaitBudget.Current!, onWait);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await attempt(state.Decision, ct);
            }
            catch (ProviderExecutionException ex) when (ex.Role == role)
            {
                if (!await RecoverAsync(ex, state, ct))
                    throw;
            }
        }
    }

    /// <summary>
    /// Sau một lỗi provider: chờ rồi thử lại cùng provider, hoặc chuyển sang provider dự phòng.
    /// Trả false khi không còn cách phục hồi (lỗi vĩnh viễn, hết ngân sách chờ, không còn provider dự phòng) để bên gọi ném lại lỗi gốc.
    /// </summary>
    private async Task<bool> RecoverAsync(
        ProviderExecutionException ex,
        Attempts state,
        CancellationToken ct
    )
    {
        var failure = ex.Failure;
        if (failure.Kind is ProviderFailureKind.AuthExpired or ProviderFailureKind.Permanent)
            return false;
        var decision = state.Decision;
        var policy = policies.Get(decision.Cli);
        var now = time.GetUtcNow().UtcDateTime;
        var remaining = state.Budget.Remaining;
        if (remaining <= TimeSpan.Zero)
            return false;
        if (
            failure.Kind
                is ProviderFailureKind.RateLimited
                    or ProviderFailureKind.Overloaded
                    or ProviderFailureKind.CircuitOpen
            && state.Retries < policy.MaxRetries
        )
        {
            var retryAt = RetryTime(policy, failure, now, state.Retries);
            if (retryAt - now <= remaining)
            {
                await WaitBeforeRetryAsync(ex, state, retryAt, ct);
                if (state.Budget.Remaining <= TimeSpan.Zero)
                    return false;
                state.Retries++;
                return true;
            }
        }
        return FallBack(state);
    }

    /// <summary>Thời điểm thử lại: lùi luỹ thừa có jitter, nhưng không sớm hơn <c>Retry-After</c> do provider báo.</summary>
    private static DateTime RetryTime(
        ProviderPolicy policy,
        ProviderFailure failure,
        DateTime now,
        int retries
    )
    {
        var seconds = Math.Min(
            policy.MaxDelaySeconds,
            policy.BaseDelaySeconds * Math.Pow(2, retries) * (0.5 + Random.Shared.NextDouble())
        );
        var retryAt = now.AddSeconds(seconds);
        return failure.RetryAfterUtc > retryAt ? failure.RetryAfterUtc.Value : retryAt;
    }

    private async Task WaitBeforeRetryAsync(
        ProviderExecutionException ex,
        Attempts state,
        DateTime retryAt,
        CancellationToken ct
    )
    {
        var decision = state.Decision;
        var failure = ex.Failure;
        var wait = new ProviderWait(ex.RunId, failure, retryAt, true);
        if (state.OnWait is not null)
            await state.OnWait(wait, ct);
        var waitStarted = time.GetTimestamp();
        try
        {
            logger.LogWarning(
                "Provider {Cli}: {Kind}; retry {Attempt} at {RetryAfterUtc}",
                decision.Cli,
                failure.Kind,
                state.Retries + 1,
                retryAt
            );
            Retries.Add(
                1,
                new KeyValuePair<string, object?>("cli", decision.Cli),
                new KeyValuePair<string, object?>("kind", failure.Kind.ToString())
            );
            var delay = retryAt - time.GetUtcNow().UtcDateTime;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, time, ct);
        }
        finally
        {
            state.Budget.Charge(time.GetElapsedTime(waitStarted));
            if (state.OnWait is not null)
                await state.OnWait(wait with { Waiting = false }, CancellationToken.None);
        }
    }

    /// <summary>Chuyển sang provider dự phòng chưa thử; false nếu không còn.</summary>
    private bool FallBack(Attempts state)
    {
        var decision = state.Decision;
        var next = fallback.Next(state.Primary, decision, state.Visited);
        if (next is null)
            return false;
        state.Visited.Add(ProviderFallbackRouter.Identity(next.Cli, next.Model));
        Fallbacks.Add(
            1,
            new KeyValuePair<string, object?>("cli", decision.Cli),
            new KeyValuePair<string, object?>("fallback_cli", next.Cli)
        );
        logger.LogWarning(
            "Provider fallback {FromCli}/{FromModel} => {ToCli}/{ToModel} at {Tier}",
            decision.Cli,
            decision.Model,
            next.Cli,
            next.Model,
            next.Tier
        );
        state.Decision = next;
        state.Retries = 0;
        return true;
    }
}
