using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Tests.Providers;

public sealed class ProviderResilienceTests
{
    [Fact]
    public async Task TwoRateLimitsRetryWithJitterThenSucceedAndAlwaysCloseWaitState()
    {
        var time = new ManualProviderTime();
        var calls = 0;
        var waits = new List<ProviderWait>();
        var coordinator = ProviderTestSupport.Coordinator(ProviderTestSupport.Registry(), time);
        var task = coordinator.ExecuteAsync(
            "executor",
            ProviderTestSupport.Decision(),
            (_, _) =>
            {
                if (++calls <= 2)
                    throw new ProviderExecutionException(new(ProviderFailureKind.RateLimited));
                return Task.FromResult("ok");
            },
            (wait, _) =>
            {
                waits.Add(wait);
                return Task.CompletedTask;
            },
            default
        );
        var first = await time.NextDelayAsync();
        Assert.InRange(first.TotalSeconds, 1, 3);
        time.Advance(first);
        var second = await time.NextDelayAsync();
        Assert.InRange(second.TotalSeconds, 2, 6);
        time.Advance(second);
        Assert.Equal("ok", await task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(3, calls);
        Assert.Equal(new[] { true, false, true, false }, waits.Select(w => w.Waiting));
    }

    [Theory]
    [InlineData(ProviderFailureKind.AuthExpired)]
    [InlineData(ProviderFailureKind.Permanent)]
    [InlineData(ProviderFailureKind.QuotaExhausted)]
    public async Task NonTransientFailureDoesNotBlindRetry(ProviderFailureKind kind)
    {
        var time = new ManualProviderTime();
        var calls = 0;
        var task = ProviderTestSupport
            .Coordinator(ProviderTestSupport.Registry(), time)
            .ExecuteAsync<string>(
                "executor",
                ProviderTestSupport.Decision(),
                (_, _) =>
                {
                    calls++;
                    throw new ProviderExecutionException(new(kind));
                },
                null,
                default
            );
        Assert.Equal(
            kind,
            (await Assert.ThrowsAsync<ProviderExecutionException>(() => task)).Failure.Kind
        );
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RetryAfterIsMinimumDelayAndTooLongHeaderStopsWithoutCallingAgain()
    {
        var time = new ManualProviderTime();
        var calls = 0;
        var coordinator = ProviderTestSupport.Coordinator(ProviderTestSupport.Registry(), time);
        var task = coordinator.ExecuteAsync(
            "executor",
            ProviderTestSupport.Decision(),
            (_, _) =>
            {
                if (++calls == 1)
                    throw new ProviderExecutionException(
                        new(
                            ProviderFailureKind.RateLimited,
                            time.GetUtcNow().UtcDateTime.AddSeconds(20)
                        )
                    );
                return Task.FromResult("ok");
            },
            null,
            default
        );
        var delay = await time.NextDelayAsync();
        Assert.Equal(TimeSpan.FromSeconds(20), delay);
        time.Advance(delay);
        Assert.Equal("ok", await task.WaitAsync(TimeSpan.FromSeconds(5)));
        calls = 0;
        await Assert.ThrowsAsync<ProviderExecutionException>(() =>
            coordinator.ExecuteAsync<string>(
                "executor",
                ProviderTestSupport.Decision(),
                (_, _) =>
                {
                    calls++;
                    throw new ProviderExecutionException(
                        new(
                            ProviderFailureKind.RateLimited,
                            time.GetUtcNow().UtcDateTime.AddMinutes(31)
                        )
                    );
                },
                null,
                default
            )
        );
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CancellationClosesWaitAndDoesNotRunAnotherPaidAttempt()
    {
        var time = new ManualProviderTime();
        var waits = new List<bool>();
        var calls = 0;
        using var cancel = new CancellationTokenSource();
        var task = ProviderTestSupport
            .Coordinator(ProviderTestSupport.Registry(), time)
            .ExecuteAsync<string>(
                "executor",
                ProviderTestSupport.Decision(),
                (_, _) =>
                {
                    calls++;
                    throw new ProviderExecutionException(new(ProviderFailureKind.Overloaded));
                },
                (wait, _) =>
                {
                    waits.Add(wait.Waiting);
                    return Task.CompletedTask;
                },
                cancel.Token
            );
        _ = await time.NextDelayAsync();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(1, calls);
        Assert.Equal(new[] { true, false }, waits);
    }

    [Fact]
    public async Task SchedulerDelayBeyondThirtyMinutesCannotStartAnotherAttempt()
    {
        var time = new ManualProviderTime();
        var calls = 0;
        var task = ProviderTestSupport
            .Coordinator(ProviderTestSupport.Registry(), time)
            .ExecuteAsync<string>(
                "executor",
                ProviderTestSupport.Decision(),
                (_, _) =>
                {
                    calls++;
                    throw new ProviderExecutionException(new(ProviderFailureKind.Overloaded));
                },
                null,
                default
            );
        _ = await time.NextDelayAsync();
        time.Advance(TimeSpan.FromMinutes(31));
        await Assert.ThrowsAsync<ProviderExecutionException>(() => task);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task OperationSharesWaitLimitAcrossQualityRoundsAndNestedRoles()
    {
        var time = new ManualProviderTime();
        var coordinator = ProviderTestSupport.Coordinator(ProviderTestSupport.Registry(), time);
        using var operation = coordinator.BeginOperation();
        var calls = 0;
        var first = coordinator.ExecuteAsync(
            "executor",
            ProviderTestSupport.Decision(),
            (_, _) =>
            {
                if (++calls == 1)
                    throw new ProviderExecutionException(
                        new(
                            ProviderFailureKind.RateLimited,
                            time.GetUtcNow().UtcDateTime.AddSeconds(1000)
                        )
                    );
                return Task.FromResult("ok");
            },
            null,
            default
        );
        time.Advance(await time.NextDelayAsync());
        Assert.Equal("ok", await first);
        var laterCalls = 0;
        await Assert.ThrowsAsync<ProviderExecutionException>(() =>
            coordinator.ExecuteAsync<string>(
                "reviewer",
                ProviderTestSupport.Decision(),
                (_, _) =>
                {
                    laterCalls++;
                    throw new ProviderExecutionException(
                        new(
                            ProviderFailureKind.RateLimited,
                            time.GetUtcNow().UtcDateTime.AddSeconds(1000)
                        ),
                        role: "reviewer"
                    );
                },
                null,
                default
            )
        );
        Assert.Equal(1, laterCalls);
    }

    [Fact]
    public async Task CliExecutionTimeUsesItsOwnTimeoutAndDoesNotConsumeWaitAllowance()
    {
        var time = new ManualProviderTime();
        var calls = 0;
        var task = ProviderTestSupport
            .Coordinator(ProviderTestSupport.Registry(), time)
            .ExecuteAsync(
                "executor",
                ProviderTestSupport.Decision(),
                (_, _) =>
                {
                    if (++calls == 1)
                    {
                        time.Advance(TimeSpan.FromMinutes(45));
                        throw new ProviderExecutionException(new(ProviderFailureKind.RateLimited));
                    }
                    return Task.FromResult("ok");
                },
                null,
                default
            );
        time.Advance(await time.NextDelayAsync());
        Assert.Equal("ok", await task);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ReviewerFailureCannotRestartTheImplementer()
    {
        var calls = 0;
        await Assert.ThrowsAsync<ProviderExecutionException>(() =>
            ProviderTestSupport
                .Coordinator(ProviderTestSupport.Registry(), new ManualProviderTime())
                .ExecuteAsync<string>(
                    "executor",
                    ProviderTestSupport.Decision(),
                    (_, _) =>
                    {
                        calls++;
                        throw new ProviderExecutionException(
                            new(ProviderFailureKind.RateLimited),
                            role: "reviewer"
                        );
                    },
                    null,
                    default
                )
        );
        Assert.Equal(1, calls);
    }
}
