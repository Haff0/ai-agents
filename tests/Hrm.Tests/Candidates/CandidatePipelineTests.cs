using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Features.Dispatch;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Dispatch;
using Hrm.Tests.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Candidates;

[Collection("WorkspaceLifecycle")]
public sealed class CandidatePipelineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Early_acceptance_or_durable_parent_cancel_stops_siblings_cleans_and_refunds(
        bool external
    )
    {
        using var dir = new TempDir();
        var origin = dir.Sub("origin");
        GitTestHelper.CreateRepo(origin);
        var rig = new CandidateTestRig();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var cancelled = 0;
        rig.Cli.Behavior = async (request, ct) =>
        {
            if (Interlocked.Increment(ref count) == 3)
                ready.SetResult();
            await ready.Task.WaitAsync(ct);
            if (!external && request.Prompt.Contains("-c1-", StringComparison.Ordinal))
            {
                await File.WriteAllTextAsync(
                    Path.Combine(request.WorkDir, "src/a.cs"),
                    "class Winner {}\n",
                    ct
                );
                return;
            }
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref cancelled);
                throw;
            }
        };
        await using var services = rig.Services(
            dir.Sub("cache"),
            new() { ["Candidates:StopEarly"] = "true" }
        );
        using var scope = services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider);
        var request = CandidateTestRig.Request(GitTestHelper.FileUrl(origin));
        var task = scope
            .ServiceProvider.GetRequiredService<IPackageExecutor>()
            .ExecuteAsync(request, default);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        if (external)
        {
            using var write = services.CreateScope();
            CandidateTestRig.Tenant(write.ServiceProvider);
            var db = write.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.WorkRequests.SingleAsync(w => w.Id == request.WorkRequestId)).RequestCancel();
            await db.SaveChangesAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                task.WaitAsync(TimeSpan.FromSeconds(15))
            );
        }
        else
        {
            var outcome = await task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(outcome.IsAccepted);
            Assert.Single(outcome.Candidates!.Where(c => c.Verdict == "Selected"));
            Assert.Equal(2, outcome.Candidates!.Count(c => c.Verdict == "Cancelled"));
        }
        if (external)
        {
            await scope
                .ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Cost.IDispatchCostRunner>()
                .CompleteAsync(request.WorkRequestId, false, default);
            using var final = services.CreateScope();
            CandidateTestRig.Tenant(final.ServiceProvider);
            var parent = await final
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .WorkRequests.SingleAsync(w => w.Id == request.WorkRequestId);
            Assert.Equal(Hrm.Domain.Tasks.WorkRequestStatus.Cancelled, parent.Status);
        }
        Assert.Equal(external ? 3 : 2, cancelled);
        Assert.Equal(3, rig.BudgetGuard.Settled.Count(c => c.Outcome is null));
        using var verify = services.CreateScope();
        CandidateTestRig.Tenant(verify.ServiceProvider);
        var candidates = await verify
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .CandidateRuns.ToListAsync();
        Assert.Equal(external ? 0 : 1, candidates.Count(c => c.Verdict == "Selected"));
        Assert.Equal(external ? 3 : 2, candidates.Count(c => c.Verdict == "Cancelled"));
        var ledger = await verify
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .AgentRuns.ToListAsync();
        foreach (var candidate in candidates)
        {
            var costs = ledger
                .Where(r => r.CandidateRunId == candidate.Id)
                .Select(r => r.CostUsd)
                .ToArray();
            if (costs.All(c => c is not null))
                Assert.Equal(costs.Sum(c => c ?? 0m), candidate.CostUsd);
        }
        var cacheRepo = Directory
            .EnumerateDirectories(
                Path.Combine(dir.Sub("cache"), "repos"),
                ".git",
                SearchOption.AllDirectories
            )
            .Single();
        var refs = GitTestHelper
            .Git(
                Path.GetDirectoryName(cacheRepo)!,
                "for-each-ref",
                "--format=%(refname)",
                "refs/heads/ai/"
            )
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(external ? 0 : 1, refs.Length);
        Assert.Empty(
            Directory.EnumerateFiles(
                Path.Combine(dir.Sub("cache"), "runs"),
                ".git",
                SearchOption.AllDirectories
            )
        );
    }

    [Fact]
    public async Task Cleanup_preserves_only_exact_winning_retry_branch_without_touching_other_groups()
    {
        using var dir = new TempDir();
        var repo = dir.Sub("repo");
        GitTestHelper.CreateRepo(repo);
        var prefix = "ai/035/P-c1-" + Guid.NewGuid().ToString("N");
        var other = "ai/035/P-c1-" + Guid.NewGuid().ToString("N");
        foreach (var branch in new[] { prefix, prefix + "-r2", prefix + "-r3", other })
            GitTestHelper.Git(repo, "branch", branch);
        var cleaner = new Hrm.Infrastructure.Dispatch.CandidateWorkspaceCleaner(
            Microsoft.Extensions.Options.Options.Create(
                new Hrm.Application.Abstractions.Workspace.WorkspaceOptions { RootPath = dir.Path }
            )
        );
        await cleaner.DeleteBranchesAsync(repo, prefix, default, prefix + "-r2");
        var refs = GitTestHelper
            .Git(repo, "for-each-ref", "--format=%(refname:short)", "refs/heads/ai/")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, refs.Length);
        Assert.Contains(prefix + "-r2", refs);
        Assert.Contains(other, refs);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            cleaner.DeleteBranchesAsync(repo, "main", default)
        );
    }

    [Fact]
    public async Task Unregistered_target_cannot_bypass_host_or_project_policy_before_any_paid_invocation()
    {
        using var dir = new TempDir();
        var origin = dir.Sub("origin");
        GitTestHelper.CreateRepo(origin);
        var rig = new CandidateTestRig();
        await using var services = rig.Services(
            dir.Sub("cache"),
            new()
            {
                ["Candidates:Targets:0:Cli"] = "claude",
                ["Candidates:Targets:0:Model"] = "unregistered",
                ["Candidates:Targets:0:Tier"] = "T4",
            }
        );
        using var scope = services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider);
        await Assert.ThrowsAsync<Hrm.Application.Abstractions.Routing.RoutingPolicyException>(() =>
            scope
                .ServiceProvider.GetRequiredService<IPackageExecutor>()
                .ExecuteAsync(CandidateTestRig.Request(GitTestHelper.FileUrl(origin)), default)
        );
        Assert.Empty(rig.BudgetGuard.Contexts);
        Assert.Empty(rig.Cli.Calls);
    }

    [Fact]
    public async Task Three_isolated_candidates_feed_only_the_selected_branch_into_the_plan()
    {
        using var dir = new TempDir();
        var origin = dir.Sub("origin");
        var sha = GitTestHelper.CreateRepo(origin);
        var rig = new CandidateTestRig();
        var allStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var started = 0;
        rig.Cli.Behavior = async (request, ct) =>
        {
            Assert.Equal(
                "class A {}\n",
                await File.ReadAllTextAsync(Path.Combine(request.WorkDir, "src/a.cs"), ct)
            );
            var index = Interlocked.Increment(ref started);
            if (index == 3)
                allStarted.SetResult();
            await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            await File.WriteAllTextAsync(
                Path.Combine(request.WorkDir, "src/a.cs"),
                $"class A {{ public int X => {index}; }}\n",
                ct
            );
        };
        await using var services = rig.Services(dir.Sub("cache"));
        using var scope = services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider);
        var packages = dir.Sub("packages");
        Directory.CreateDirectory(packages);
        await File.WriteAllTextAsync(
            Path.Combine(packages, "P.md"),
            Pkg.FrontMatter(id: "P", extra: "candidates: 3", scopeBlock: "files_scope: [src/**]")
        );
        var result = await scope
            .ServiceProvider.GetRequiredService<PlanDispatcher>()
            .RunAsync(
                new(
                    "003",
                    GitTestHelper.FileUrl(origin),
                    "main",
                    packages,
                    Approved: true,
                    ReportDirectory: dir.Sub("reports")
                ),
                default
            );
        Assert.Equal(DispatchStatus.Completed, result.Status);
        var row = Assert.Single(result.Report!.Packages);
        Assert.Equal(3, row.Candidates!.Count);
        var selected = Assert.Single(row.Candidates.Where(c => c.Verdict == "Selected"));
        Assert.Equal(selected.Outcome.Branch, row.Branch);
        Assert.Single(result.Report.Merged);
        Assert.Equal(3, rig.Cli.Calls.Select(c => c.WorkDir).Distinct().Count());
        var repo = result.IntegrationRepoPath!;
        Assert.Equal(
            GitTestHelper.Git(repo, "rev-parse", row.Branch! + "^{tree}").Trim(),
            GitTestHelper.Git(repo, "rev-parse", "integration/003^{tree}").Trim()
        );
        var refs = GitTestHelper.Git(
            repo,
            "for-each-ref",
            "--format=%(refname:short)",
            "refs/heads/ai/"
        );
        Assert.Equal(row.Branch, refs.Trim());
        Assert.Equal(sha, GitTestHelper.Git(origin, "rev-parse", "main").Trim());
        Assert.Empty(
            Directory
                .EnumerateDirectories(
                    Path.Combine(dir.Sub("cache"), "runs"),
                    "*",
                    SearchOption.AllDirectories
                )
                .Where(p => File.Exists(Path.Combine(p, ".git")))
        );
        using var verify = services.CreateScope();
        CandidateTestRig.Tenant(verify.ServiceProvider);
        var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(3, await db.CandidateRuns.CountAsync());
        Assert.Equal(1, await db.CandidateRuns.CountAsync(c => c.Verdict == "Selected"));
        Assert.All(await db.AgentRuns.ToListAsync(), run => Assert.NotNull(run.CandidateRunId));
        Assert.Equal(6, rig.BudgetGuard.Contexts.Count);
        Assert.Equal(3, rig.BudgetGuard.Settled.Count(x => x.Outcome is not null));
        Assert.Equal(3, rig.BudgetGuard.Settled.Count(x => x.Outcome is null)); // reviewer is a fake, so its prepaid slots are unused.
        Assert.NotNull(selected.Score);
        Assert.True(selected.Score.Eligible);
    }

    [Theory]
    [InlineData("baseline")]
    [InlineData("agent-lies")]
    [InlineData("test-loss")]
    [InlineData("config-tamper")]
    [InlineData("review")]
    [InlineData("budget")]
    public async Task Failed_trust_boundary_selects_nobody_and_cleans_all_branches(string scenario)
    {
        using var dir = new TempDir();
        var origin = dir.Sub("origin");
        GitTestHelper.CreateRepo(origin);
        var rig = new CandidateTestRig();
        if (scenario == "budget")
            rig.BudgetGuard.DenyAt = 4;
        if (scenario == "review")
            rig.Review.Reject = true;
        rig.Cli.Behavior = async (request, ct) =>
        {
            await File.WriteAllTextAsync(
                Path.Combine(request.WorkDir, "src/a.cs"),
                "class Changed {}\n",
                ct
            );
            if (scenario == "config-tamper")
                await File.WriteAllTextAsync(
                    Path.Combine(request.WorkDir, "src/data.json"),
                    "{}",
                    ct
                );
        };
        rig.Validation.Behavior = path =>
            scenario == "baseline" ? new(false, "baseline failure")
            : File.ReadAllText(Path.Combine(path, "src/a.cs")).Contains("Changed")
            && scenario == "agent-lies"
                ? new(false, "host build failure", 10, ExecutedTests: 10)
            : File.ReadAllText(Path.Combine(path, "src/a.cs")).Contains("Changed")
            && scenario == "test-loss"
                ? new(true, "host sees fewer tests", 9, ExecutedTests: 9)
            : new(true, "host green", 10, ExecutedTests: 10);
        await using var services = rig.Services(dir.Sub("cache"));
        using var scope = services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider);
        var executor = scope.ServiceProvider.GetRequiredService<IPackageExecutor>();
        var request = CandidateTestRig.Request(GitTestHelper.FileUrl(origin));
        if (scenario == "budget")
            await Assert.ThrowsAsync<Hrm.Application.Abstractions.Cost.BudgetExceededException>(
                () =>
                    executor.ExecuteAsync(request, default)
            );
        else
        {
            var outcome = await executor.ExecuteAsync(request, default);
            Assert.False(outcome.IsAccepted);
            Assert.Null(outcome.Branch);
            Assert.Equal(3, outcome.Candidates!.Count);
            Assert.DoesNotContain(outcome.Candidates, c => c.Verdict == "Selected");
        }
        if (scenario is "baseline" or "budget")
            Assert.Empty(rig.Cli.Calls);
        var cacheRepo = Directory
            .EnumerateDirectories(
                Path.Combine(dir.Sub("cache"), "repos"),
                ".git",
                SearchOption.AllDirectories
            )
            .Single();
        Assert.Empty(
            GitTestHelper
                .Git(
                    Path.GetDirectoryName(cacheRepo)!,
                    "for-each-ref",
                    "--format=%(refname)",
                    "refs/heads/ai/"
                )
                .Trim()
        );
        Assert.All(rig.BudgetGuard.Settled, r => Assert.True(r.Reservation.IsClosed));
    }
}
