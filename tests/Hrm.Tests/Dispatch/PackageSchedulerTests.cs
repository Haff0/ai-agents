using System.Collections.Concurrent;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Features.Dispatch;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Dispatch;

public class PackageSchedulerTests
{
    private sealed class FakeExecutor : IPackageExecutor
    {
        private int _running;
        private int _peak;
        private readonly object _gate = new();

        public Func<
            PackageExecutionRequest,
            CancellationToken,
            Task<PackageOutcome>
        >? Behavior
        { get; set; }
        public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(40);
        public ConcurrentDictionary<string, DateTime> Started { get; } = new();
        public ConcurrentDictionary<string, DateTime> Finished { get; } = new();
        public ConcurrentDictionary<string, string> BaseBranches { get; } = new();
        public int Peak => _peak;

        public async Task<PackageOutcome> ExecuteAsync(
            PackageExecutionRequest request,
            CancellationToken ct
        )
        {
            var id = request.Package.Id;
            lock (_gate)
            {
                _running++;
                _peak = Math.Max(_peak, _running);
            }

            Started[id] = DateTime.UtcNow;
            BaseBranches[id] = request.BaseBranch;
            try
            {
                if (Behavior is not null)
                    return await Behavior(request, ct);
                await Task.Delay(Delay, ct);
                return Accepted(id);
            }
            finally
            {
                Finished[id] = DateTime.UtcNow;
                lock (_gate)
                    _running--;
            }
        }
    }

    internal static PackageOutcome Accepted(string id) =>
        new(
            id,
            PackageOutcomeStatus.Accepted,
            null,
            null,
            "T2",
            1,
            $"ai/003/{id}",
            RepoPath: "/repo"
        );

    private static PackageOutcome Failed(string id, string reason = "boom") =>
        new(id, PackageOutcomeStatus.Failed, reason, null, "T2", 1, null);

    private static SchedulerRequest Request(
        int maxParallel = 3,
        bool failFast = false,
        PlanRunBudget? budget = null,
        Func<WorkPackage, string>? baseBranch = null,
        Func<WorkPackage, PackageOutcome, CancellationToken, Task<PackageOutcome>>? after = null
    ) =>
        new(
            Guid.NewGuid(),
            "https://example.com/r.git",
            baseBranch ?? (_ => "main"),
            maxParallel,
            failFast,
            Budget: budget,
            AfterAccepted: after
        );

    private static PackageScheduler Scheduler(IPackageExecutor executor) =>
        new(executor, NullLogger<PackageScheduler>.Instance);

    private static PackageGraph Graph(params WorkPackage[] packages)
    {
        var graph = PackageGraph.Build(packages, rejectScopeOverlap: false);
        Assert.True(graph.IsValid, string.Join("; ", graph.Issues));
        return graph;
    }

    [Fact]
    public async Task DependentStartsOnlyAfterAllDependenciesAccepted()
    {
        var executor = new FakeExecutor { Delay = TimeSpan.FromMilliseconds(80) };
        var graph = Graph(
            Pkg.Make("C", dependsOn: new[] { "A", "B" }),
            Pkg.Make("A"),
            Pkg.Make("B")
        );

        var result = await Scheduler(executor).RunAsync(graph, Request(), CancellationToken.None);

        Assert.All(result.Outcomes, o => Assert.True(o.IsAccepted));
        Assert.True(executor.Started["C"] >= executor.Finished["A"]);
        Assert.True(executor.Started["C"] >= executor.Finished["B"]);
        // A và B độc lập nên chạy chồng thời gian.
        Assert.True(executor.Started["B"] < executor.Finished["A"]);
        Assert.Equal(new[] { "A", "B", "C" }, result.Outcomes.Select(o => o.PackageId));
    }

    [Fact]
    public async Task NeverExceedsMaxParallel()
    {
        var executor = new FakeExecutor { Delay = TimeSpan.FromMilliseconds(60) };
        var graph = Graph(Enumerable.Range(1, 7).Select(i => Pkg.Make($"P{i}")).ToArray());

        var result = await Scheduler(executor)
            .RunAsync(graph, Request(maxParallel: 2), CancellationToken.None);

        Assert.Equal(7, result.Outcomes.Count(o => o.IsAccepted));
        Assert.Equal(2, executor.Peak);
        Assert.Equal(2, result.PeakParallel);
    }

    [Fact]
    public async Task OverlappingScopes_NeverRunTogether_ButOthersDo()
    {
        var executor = new FakeExecutor { Delay = TimeSpan.FromMilliseconds(120) };
        var graph = Graph(
            Pkg.Make("A", scope: new[] { "src/shared/**" }),
            Pkg.Make("B", scope: new[] { "src/shared/x.cs" }),
            Pkg.Make("C", scope: new[] { "docs/**" })
        );

        var result = await Scheduler(executor)
            .RunAsync(graph, Request(maxParallel: 3), CancellationToken.None);

        Assert.All(result.Outcomes, o => Assert.True(o.IsAccepted));
        // B chỉ bắt đầu sau khi A kết thúc; C chạy song song với A.
        Assert.True(executor.Started["B"] >= executor.Finished["A"]);
        Assert.True(executor.Started["C"] < executor.Finished["A"]);
    }

    [Fact]
    public async Task FailedPackage_BlocksItsDescendants_ButNotIndependentBranches()
    {
        var executor = new FakeExecutor
        {
            Behavior = (req, ct) =>
                Task.FromResult(req.Package.Id == "A" ? Failed("A") : Accepted(req.Package.Id)),
        };
        var graph = Graph(
            Pkg.Make("A"),
            Pkg.Make("B", dependsOn: new[] { "A" }),
            Pkg.Make("C", dependsOn: new[] { "B" }),
            Pkg.Make("X")
        );

        var result = await Scheduler(executor).RunAsync(graph, Request(), CancellationToken.None);

        var byId = result.Outcomes.ToDictionary(o => o.PackageId);
        Assert.Equal(PackageOutcomeStatus.Failed, byId["A"].Status);
        Assert.Equal(PackageOutcomeStatus.Blocked, byId["B"].Status);
        Assert.Contains("A", byId["B"].Reason);
        Assert.Equal(PackageOutcomeStatus.Blocked, byId["C"].Status);
        Assert.Contains("B", byId["C"].Reason);
        Assert.Equal(PackageOutcomeStatus.Accepted, byId["X"].Status);
        Assert.False(executor.Started.ContainsKey("B"));
        Assert.False(executor.Started.ContainsKey("C"));
    }

    [Fact]
    public async Task FailFast_CancelsRunningAndPending()
    {
        var executor = new FakeExecutor
        {
            Behavior = async (req, ct) =>
            {
                if (req.Package.Id == "A")
                {
                    await Task.Delay(30, ct);
                    return Failed("A");
                }

                await Task.Delay(TimeSpan.FromSeconds(30), ct); // chỉ dừng khi bị huỷ
                return Accepted(req.Package.Id);
            },
        };
        var graph = Graph(Pkg.Make("A"), Pkg.Make("B"), Pkg.Make("C", dependsOn: new[] { "B" }));

        var result = await Scheduler(executor)
            .RunAsync(graph, Request(failFast: true), CancellationToken.None);

        var byId = result.Outcomes.ToDictionary(o => o.PackageId);
        Assert.Equal(PackageOutcomeStatus.Failed, byId["A"].Status);
        Assert.Equal(PackageOutcomeStatus.Cancelled, byId["B"].Status);
        Assert.Equal(PackageOutcomeStatus.Cancelled, byId["C"].Status);
        Assert.False(result.Cancelled); // không phải huỷ từ bên ngoài
    }

    [Fact]
    public async Task ExternalCancellation_CancelsEverything()
    {
        using var cts = new CancellationTokenSource();
        var executor = new FakeExecutor
        {
            Behavior = async (req, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return Accepted(req.Package.Id);
            },
        };
        var graph = Graph(Pkg.Make("A"), Pkg.Make("B"), Pkg.Make("C", dependsOn: new[] { "A" }));

        var run = Scheduler(executor).RunAsync(graph, Request(maxParallel: 2), cts.Token);
        await Task.Delay(100);
        cts.Cancel();
        var result = await run;

        Assert.True(result.Cancelled);
        Assert.All(result.Outcomes, o => Assert.Equal(PackageOutcomeStatus.Cancelled, o.Status));
    }

    [Fact]
    public async Task ExecutorException_BecomesFailedOutcome_AndOthersContinue()
    {
        var executor = new FakeExecutor
        {
            Behavior = (req, ct) =>
                req.Package.Id == "A"
                    ? throw new InvalidOperationException("kaboom")
                    : Task.FromResult(Accepted(req.Package.Id)),
        };
        var graph = Graph(Pkg.Make("A"), Pkg.Make("B"));

        var result = await Scheduler(executor).RunAsync(graph, Request(), CancellationToken.None);

        var byId = result.Outcomes.ToDictionary(o => o.PackageId);
        Assert.Equal(PackageOutcomeStatus.Failed, byId["A"].Status);
        Assert.Contains("kaboom", byId["A"].Reason);
        Assert.Equal(PackageOutcomeStatus.Accepted, byId["B"].Status);
    }

    [Fact]
    public async Task AfterAcceptedHook_RunsSerially_AndCanBlockPackage()
    {
        var inHook = 0;
        var peakInHook = 0;
        var executor = new FakeExecutor { Delay = TimeSpan.FromMilliseconds(10) };
        var graph = Graph(
            Pkg.Make("A"),
            Pkg.Make("B"),
            Pkg.Make("C"),
            Pkg.Make("D", dependsOn: new[] { "B" })
        );

        async Task<PackageOutcome> Hook(
            WorkPackage pkg,
            PackageOutcome outcome,
            CancellationToken ct
        )
        {
            var now = Interlocked.Increment(ref inHook);
            InterlockedMax(ref peakInHook, now);
            await Task.Delay(40, ct);
            Interlocked.Decrement(ref inHook);
            return pkg.Id == "B"
                ? outcome with
                {
                    Status = PackageOutcomeStatus.Blocked,
                    Reason = "conflict",
                }
                : outcome;
        }

        var result = await Scheduler(executor)
            .RunAsync(graph, Request(maxParallel: 3, after: Hook), CancellationToken.None);

        var byId = result.Outcomes.ToDictionary(o => o.PackageId);
        Assert.Equal(1, peakInHook);
        Assert.Equal(PackageOutcomeStatus.Blocked, byId["B"].Status);
        Assert.Equal(PackageOutcomeStatus.Blocked, byId["D"].Status); // hạ nguồn của package bị chặn khi hợp nhất
        Assert.Equal(PackageOutcomeStatus.Accepted, byId["A"].Status);
        Assert.Equal(PackageOutcomeStatus.Accepted, byId["C"].Status);
    }

    [Fact]
    public async Task BaseBranchIsResolvedWhenPackageStarts()
    {
        var merged = false;
        var executor = new FakeExecutor { Delay = TimeSpan.FromMilliseconds(20) };
        var graph = Graph(Pkg.Make("A"), Pkg.Make("B", dependsOn: new[] { "A" }));

        Task<PackageOutcome> Hook(WorkPackage pkg, PackageOutcome outcome, CancellationToken ct)
        {
            merged = true;
            return Task.FromResult(outcome);
        }

        await Scheduler(executor)
            .RunAsync(
                graph,
                Request(baseBranch: _ => merged ? "integration/003" : "main", after: Hook),
                CancellationToken.None
            );

        Assert.Equal("main", executor.BaseBranches["A"]);
        Assert.Equal("integration/003", executor.BaseBranches["B"]);
    }

    [Fact]
    public async Task ExhaustedBudget_BlocksPackagesThatHaveNotStarted()
    {
        var budget = new PlanRunBudget(1);
        var executor = new FakeExecutor
        {
            Behavior = (req, ct) =>
            {
                Assert.True(req.Budget!.TryConsume());
                return Task.FromResult(Accepted(req.Package.Id));
            },
        };
        var graph = Graph(Pkg.Make("A"), Pkg.Make("B", dependsOn: new[] { "A" }));

        var result = await Scheduler(executor)
            .RunAsync(graph, Request(budget: budget), CancellationToken.None);

        var byId = result.Outcomes.ToDictionary(o => o.PackageId);
        Assert.Equal(PackageOutcomeStatus.Accepted, byId["A"].Status);
        Assert.Equal(PackageOutcomeStatus.Blocked, byId["B"].Status);
        Assert.Contains("ngân sách", byId["B"].Reason);
    }

    [Fact]
    public async Task InvalidGraph_IsRejected()
    {
        var graph = PackageGraph.Build(new[] { Pkg.Make("A", dependsOn: new[] { "A" }) });
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Scheduler(new FakeExecutor()).RunAsync(graph, Request(), CancellationToken.None)
        );
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        do
        {
            current = Volatile.Read(ref target);
            if (value <= current)
                return;
        } while (Interlocked.CompareExchange(ref target, value, current) != current);
    }
}

public class PlanRunBudgetTests
{
    [Fact]
    public void Limit_IsEnforced()
    {
        var budget = new PlanRunBudget(2);
        Assert.True(budget.TryConsume());
        Assert.False(budget.Exhausted);
        Assert.True(budget.TryConsume());
        Assert.True(budget.Exhausted);
        Assert.False(budget.TryConsume());
        Assert.Equal(2, budget.Used);
    }

    [Fact]
    public void ZeroLimit_MeansUnlimited_ButStillCounts()
    {
        var budget = new PlanRunBudget(0);
        for (var i = 0; i < 50; i++)
            Assert.True(budget.TryConsume());
        Assert.False(budget.Exhausted);
        Assert.Equal(50, budget.Used);
    }

    [Fact]
    public async Task ConcurrentConsumers_NeverExceedLimit()
    {
        var budget = new PlanRunBudget(10);
        var granted = 0;
        await Task.WhenAll(
            Enumerable
                .Range(0, 50)
                .Select(_ =>
                    Task.Run(() =>
                    {
                        if (budget.TryConsume())
                            Interlocked.Increment(ref granted);
                    })
                )
        );

        Assert.Equal(10, granted);
        Assert.Equal(10, budget.Used);
    }
}
