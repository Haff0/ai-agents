using System.Collections.Concurrent;
using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Features.Candidates;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Candidates;

public sealed class CandidateSchedulerTests
{
    private sealed class History : ICandidateHistory
    {
        public ConcurrentBag<CandidateResult> Results { get; } = new();
        public bool FailCost { get; init; }

        public Task<bool> CancellationRequestedAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(false);

        public Task StartAsync(
            PackageExecutionRequest request,
            Guid group,
            IReadOnlyList<CandidateExecution> candidates,
            CancellationToken ct
        ) => Task.CompletedTask;

        public Task<decimal?> CostAsync(Guid work, Guid candidate, CancellationToken ct) =>
            FailCost
                ? throw new IOException("ledger unavailable")
                : Task.FromResult<decimal?>(0.1m);

        public Task CompleteAsync(Guid work, CandidateResult result, CancellationToken ct)
        {
            Results.Add(result);
            return Task.CompletedTask;
        }
    }

    private sealed class Lease : ICandidateBudgetLease, IDisposable
    {
        public IDisposable Enter(Guid id) => this;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void Dispose() { }
    }

    private sealed class Runner(
        Func<CandidateExecution, CancellationToken, Task<PackageOutcome>> run
    ) : ICandidateRunner
    {
        public Task<PackageOutcome> RunAsync(CandidateExecution candidate, CancellationToken ct) =>
            run(candidate, ct);
    }

    private static PackageOutcome Green(CandidateExecution c) =>
        CandidatePolicyScoreTests.Result(c.Index, CandidatePolicyScoreTests.Green).Outcome with
        {
            CandidateScore = CandidatePolicyScoreTests.Green,
        };

    [Fact]
    public async Task Shared_process_capacity_bounds_multiple_groups_while_every_member_runs()
    {
        var policy = Options.Create(new CandidatePolicy { MaxParallel = 2, StopEarly = false });
        using var capacity = new CandidateCapacity(policy);
        var history = new History();
        var scheduler = new CandidateScheduler(capacity, new CandidateScorer(), history, policy);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var peak = 0;
        var calls = 0;
        var runner = new Runner(
            async (c, ct) =>
            {
                var count = Interlocked.Increment(ref active);
                Interlocked.Increment(ref calls);
                Interlocked.Exchange(ref peak, Math.Max(peak, count));
                if (count == 2)
                    ready.TrySetResult();
                try
                {
                    await release.Task.WaitAsync(ct);
                    return Green(c);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            }
        );
        var task1 = scheduler.RunAsync(
            CandidateTestRig.Executions(CandidateTestRig.Request()),
            runner,
            new Lease(),
            default
        );
        var task2 = scheduler.RunAsync(
            CandidateTestRig.Executions(CandidateTestRig.Request()),
            runner,
            new Lease(),
            default
        );
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, Volatile.Read(ref calls));
        release.SetResult();
        var groups = await Task.WhenAll(task1, task2).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, peak);
        Assert.Equal(6, calls);
        Assert.All(
            groups,
            g =>
            {
                Assert.Equal(3, g.Candidates.Count);
                Assert.NotNull(g.Winner);
            }
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Early_success_or_external_cancel_joins_all_children_before_return(
        bool external
    )
    {
        var policy = Options.Create(new CandidatePolicy { MaxParallel = 3, StopEarly = true });
        using var capacity = new CandidateCapacity(policy);
        var history = new History();
        var scheduler = new CandidateScheduler(capacity, new CandidateScorer(), history, policy);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var ended = 0;
        var cancelled = 0;
        using var cancel = new CancellationTokenSource();
        var runner = new Runner(
            async (c, ct) =>
            {
                if (Interlocked.Increment(ref started) == 3)
                    ready.SetResult();
                try
                {
                    await ready.Task.WaitAsync(ct);
                    if (!external && c.Index == 1)
                        return Green(c);
                    await Task.Delay(Timeout.Infinite, ct);
                    throw new InvalidOperationException("unreachable");
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Increment(ref cancelled);
                    throw;
                }
                finally
                {
                    Interlocked.Increment(ref ended);
                }
            }
        );
        var task = scheduler.RunAsync(
            CandidateTestRig.Executions(CandidateTestRig.Request()),
            runner,
            new Lease(),
            cancel.Token
        );
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (external)
        {
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                task.WaitAsync(TimeSpan.FromSeconds(10))
            );
            Assert.DoesNotContain(history.Results, r => r.Verdict == "Selected");
        }
        else
        {
            var result = await task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, result.Winner!.Index);
            Assert.Equal(2, result.Candidates.Count(c => c.Verdict == "Cancelled"));
        }
        Assert.Equal(3, ended);
        Assert.Equal(external ? 3 : 2, cancelled);
    }

    [Fact]
    public async Task Ledger_failure_cancels_inflight_siblings_and_joins_them_before_throwing()
    {
        var policy = Options.Create(new CandidatePolicy { StopEarly = false });
        using var capacity = new CandidateCapacity(policy);
        var scheduler = new CandidateScheduler(
            capacity,
            new CandidateScorer(),
            new History { FailCost = true },
            policy
        );
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var ended = 0;
        var runner = new Runner(
            async (c, ct) =>
            {
                if (Interlocked.Increment(ref started) == 3)
                    ready.SetResult();
                try
                {
                    await ready.Task.WaitAsync(ct);
                    if (c.Index == 1)
                        return Green(c);
                    await Task.Delay(Timeout.Infinite, ct);
                    throw new InvalidOperationException("unreachable");
                }
                finally
                {
                    Interlocked.Increment(ref ended);
                }
            }
        );
        await Assert.ThrowsAsync<IOException>(() =>
            scheduler
                .RunAsync(
                    CandidateTestRig.Executions(CandidateTestRig.Request()),
                    runner,
                    new Lease(),
                    default
                )
                .WaitAsync(TimeSpan.FromSeconds(10))
        );
        Assert.Equal(3, ended);
    }

    [Fact]
    public async Task One_exception_does_not_hide_other_results_or_leak_exception_secrets()
    {
        var policy = Options.Create(new CandidatePolicy { StopEarly = false });
        using var capacity = new CandidateCapacity(policy);
        var scheduler = new CandidateScheduler(
            capacity,
            new CandidateScorer(),
            new History(),
            policy
        );
        var result = await scheduler.RunAsync(
            CandidateTestRig.Executions(CandidateTestRig.Request()),
            new Runner(
                (c, _) =>
                    c.Index == 1
                        ? throw new IOException("password=never-leak")
                        : Task.FromResult(Green(c))
            ),
            new Lease(),
            default
        );
        Assert.Equal(2, result.Winner!.Index);
        Assert.Equal(3, result.Candidates.Count);
        Assert.DoesNotContain("never-leak", result.Candidates[0].Reason);
    }
}
