using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Providers;
using Hrm.Infrastructure.Providers;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Providers;

public sealed class ProviderGateTests
{
    [Fact]
    public async Task ConcurrencyIsBoundedPerProviderAndCancellationReleasesQueuedWaiter()
    {
        var policy = ProviderTestSupport.Policy();
        policy.MaxConcurrency = 1;
        using var gate = new ProviderGate(
            ProviderTestSupport.Registry(policy),
            new ManualProviderTime()
        );
        using var first = (await gate.EnterAsync("claude", default)).Lease!;
        using var cancelled = new CancellationTokenSource();
        var queued = gate.EnterAsync("CLAUDE", cancelled.Token);
        Assert.False(queued.IsCompleted);
        using var other = (await gate.EnterAsync("codex", default)).Lease!;
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        first.Dispose();
        using var next = (await gate.EnterAsync("claude", default)).Lease!;
        Assert.NotNull(next);
    }

    [Fact]
    public async Task CircuitAllowsOnlyOneHalfOpenProbeAndOldSuccessCannotCloseIt()
    {
        var time = new ManualProviderTime();
        var policy = ProviderTestSupport.Policy();
        policy.CircuitFailureThreshold = 1;
        using var gate = new ProviderGate(ProviderTestSupport.Registry(policy), time);
        using var failing = (await gate.EnterAsync("claude", default)).Lease!;
        using var old = (await gate.EnterAsync("claude", default)).Lease!;
        failing.Report(new(ProviderFailureKind.Overloaded), false);
        failing.Dispose();
        old.Report(null, true);
        old.Dispose();
        Assert.Equal(
            ProviderFailureKind.CircuitOpen,
            (await gate.EnterAsync("claude", default)).Rejection!.Kind
        );
        time.Advance(TimeSpan.FromSeconds(60));
        using var probe = (await gate.EnterAsync("claude", default)).Lease!;
        Assert.NotNull((await gate.EnterAsync("claude", default)).Rejection);
        probe.Report(null, true);
        probe.Dispose();
        using var resumed = (await gate.EnterAsync("claude", default)).Lease!;
        Assert.NotNull(resumed);
    }

    [Fact]
    public async Task RetryAfterAndAuthHoldPreventNewPhysicalInvocations()
    {
        var time = new ManualProviderTime();
        using var gate = new ProviderGate(ProviderTestSupport.Registry(), time);
        using (var lease = (await gate.EnterAsync("claude", default)).Lease!)
            lease.Report(
                new(ProviderFailureKind.RateLimited, time.GetUtcNow().UtcDateTime.AddSeconds(9)),
                false
            );
        Assert.Equal(
            ProviderFailureKind.RateLimited,
            (await gate.EnterAsync("claude", default)).Rejection!.Kind
        );
        time.Advance(TimeSpan.FromSeconds(9));
        using (var lease = (await gate.EnterAsync("claude", default)).Lease!)
            lease.Report(new(ProviderFailureKind.AuthExpired), false);
        Assert.Equal(
            ProviderFailureKind.AuthExpired,
            (await gate.EnterAsync("claude", default)).Rejection!.Kind
        );
    }

    [Fact]
    public async Task ClosedCircuitReturnsStructuredNonInvocationAndDoesNotCallInnerRunner()
    {
        var time = new ManualProviderTime();
        var policy = ProviderTestSupport.Policy();
        policy.CircuitFailureThreshold = 1;
        using var gate = new ProviderGate(ProviderTestSupport.Registry(policy), time);
        var inner = new FailingRunner();
        var runner = new ProviderAwareAiCliRunner(
            inner,
            gate,
            new Classifier(),
            time,
            NullLogger<ProviderAwareAiCliRunner>.Instance
        );
        var first = await runner.RunAsync(ProviderTestSupport.Request(), default);
        var blocked = await runner.RunAsync(ProviderTestSupport.Request(), default);
        Assert.Equal(1, inner.Calls);
        Assert.True(first.InvocationStarted);
        Assert.False(blocked.InvocationStarted);
        Assert.Equal(ProviderFailureKind.CircuitOpen, blocked.ProviderFailure!.Kind);
    }

    [Fact]
    public async Task TimeSpentWaitingForSlotCountsTowardTotalWaitLimit()
    {
        var time = new ManualProviderTime();
        var policy = ProviderTestSupport.Policy();
        policy.MaxConcurrency = 1;
        var registry = ProviderTestSupport.Registry(policy);
        using var gate = new ProviderGate(registry, time);
        using var held = (await gate.EnterAsync("claude", default)).Lease!;
        var inner = new FailingRunner();
        var runner = new ProviderAwareAiCliRunner(
            inner,
            gate,
            new Classifier(),
            time,
            NullLogger<ProviderAwareAiCliRunner>.Instance
        );
        var task = ProviderTestSupport
            .Coordinator(registry, time)
            .ExecuteAsync<string>(
                "executor",
                ProviderTestSupport.Decision(),
                async (_, ct) =>
                {
                    var result = await runner.RunAsync(ProviderTestSupport.Request(), ct);
                    throw new ProviderExecutionException(result.ProviderFailure!);
                },
                null,
                default
            );
        Assert.False(task.IsCompleted);
        time.Advance(TimeSpan.FromMinutes(31));
        held.Dispose();
        await Assert.ThrowsAsync<ProviderExecutionException>(() => task);
        Assert.Equal(0, inner.Calls);
    }

    private sealed class FailingRunner : IAiCliRunner
    {
        public int Calls;

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(ProviderTestSupport.Result(1));
        }
    }

    private sealed class Classifier : IProviderErrorClassifier
    {
        public ProviderFailure? Classify(string cli, AiCliResult result, DateTime nowUtc) =>
            new(ProviderFailureKind.Overloaded);
    }
}
