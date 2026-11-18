using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Features.Dispatch;
using Hrm.Tests.Dispatch;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Providers;

public sealed class ProviderReviewerTests
{
    [Fact]
    public async Task ReviewerRetriesWithoutRerunningImplementerAndKeepsTemplateMetadata()
    {
        using var temp = new TempDir();
        var time = new ManualProviderTime();
        var runner = new Runner();
        var git = new Git();
        var reviewer = Reviewer(runner, git, time);
        var task = reviewer.ReviewAsync(Request(temp.Path), default);
        for (var i = 0; i < 2; i++)
            time.Advance(await time.NextDelayAsync());
        Assert.Equal(
            ReviewDecisionKind.Accept,
            (await task.WaitAsync(TimeSpan.FromSeconds(5))).Decision
        );
        Assert.Equal(3, runner.Calls);
        Assert.Equal(0, git.Restores);
        Assert.Equal(
            ("reviewer/review", 1),
            (runner.Last!.PromptTemplateId, runner.Last.PromptTemplateVersion)
        );
    }

    [Theory]
    [InlineData(ProviderFailureKind.AuthExpired)]
    [InlineData(ProviderFailureKind.Permanent)]
    public async Task ReviewerDoesNotBlindRetryNonTransientFailure(ProviderFailureKind failure)
    {
        using var temp = new TempDir();
        var runner = new Runner { Failure = failure };
        var ex = await Assert.ThrowsAsync<ProviderExecutionException>(() =>
            Reviewer(runner, new Git(), new ManualProviderTime())
                .ReviewAsync(Request(temp.Path), default)
        );
        Assert.Equal("reviewer", ex.Role);
        Assert.Equal(1, runner.Calls);
    }

    [Fact]
    public async Task MutatingFailedReviewerIsRestoredAndCannotStartAnotherAttempt()
    {
        using var temp = new TempDir();
        var git = new Git();
        var runner = new Runner { Mutate = () => git.Dirty = true };
        await Assert.ThrowsAsync<ReviewUnavailableException>(() =>
            Reviewer(runner, git, new ManualProviderTime()).ReviewAsync(Request(temp.Path), default)
        );
        Assert.False(git.Dirty);
        Assert.Equal(1, git.Restores);
        Assert.Equal(1, runner.Calls);
    }

    [Fact]
    public async Task RetryCannotBypassThePlanRunBudget()
    {
        using var temp = new TempDir();
        var time = new ManualProviderTime();
        var runner = new Runner();
        var budget = new PlanRunBudget(1);
        Assert.True(budget.TryConsume()); // caller accounts for the initial review
        var task = Reviewer(runner, new Git(), time)
            .ReviewAsync(Request(temp.Path) with { RetryBudget = budget }, default);
        time.Advance(await time.NextDelayAsync());
        await Assert.ThrowsAsync<ReviewUnavailableException>(() => task);
        Assert.Equal(1, runner.Calls);
        Assert.Equal(1, budget.Used);
    }

    private static CliPackageReviewer Reviewer(Runner runner, Git git, TimeProvider time) =>
        new(
            null!,
            runner,
            Options.Create(new DispatchOptions()),
            NullLogger<CliPackageReviewer>.Instance,
            providerResilience: ProviderTestSupport.Coordinator(
                ProviderTestSupport.Registry(),
                time
            ),
            workspaceGit: git
        );

    private static PackageReviewRequest Request(string path) =>
        new(
            Pkg.Make("PKG-1"),
            new(path, "ai/test", "abc", path),
            null!,
            ProviderTestSupport.Decision(),
            "abc",
            1
        );

    private sealed class Runner : IAiCliRunner
    {
        public int Calls;
        public AiCliRequest? Last;
        public Action? Mutate;
        public ProviderFailureKind Failure = ProviderFailureKind.RateLimited;

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Calls++;
            Last = request;
            Mutate?.Invoke();
            if (Calls <= 2)
                return Task.FromResult(
                    ProviderTestSupport.Result(1) with
                    {
                        ProviderFailure = new(Failure),
                    }
                );
            Directory.CreateDirectory(Path.Combine(request.WorkDir, ".ai-run"));
            File.WriteAllText(
                Path.Combine(request.WorkDir, ".ai-run", "review.json"),
                "{\"package_id\":\"PKG-1\",\"decision\":\"accept\",\"findings\":[]}"
            );
            return Task.FromResult(ProviderTestSupport.Result());
        }
    }

    private sealed class Git : IWorkspaceGit
    {
        public bool Dirty;
        public int Restores;

        public Task<WorkspaceSnapshot> SnapshotAsync(string path, CancellationToken ct) =>
            Task.FromResult(new WorkspaceSnapshot("head", Dirty ? "modified" : "clean"));

        public Task RestoreAsync(string path, WorkspaceSnapshot snapshot, CancellationToken ct)
        {
            Restores++;
            Dirty = false;
            return Task.CompletedTask;
        }

        public Task<bool> CommitPendingAsync(string path, string message, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
