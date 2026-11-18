using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Reviews;
using Hrm.Tests.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Reviews;

[Collection("WorkspaceLifecycle")]
public sealed class ReviewWorkflowTests
{
    [Fact]
    public async Task Repair_invocation_keeps_same_round_budget_and_persists_its_history()
    {
        using var rig = new ReviewTestRig(false, new() { ["Repair:Enabled"] = "true" });
        var invocations = 0;
        rig.Pipeline.Cli.Behavior = (request, _) =>
        {
            File.WriteAllText(
                Path.Combine(request.WorkDir, "src/a.cs"),
                "class Renamed {} // revision " + Interlocked.Increment(ref invocations) + "\n"
            );
            return Task.CompletedTask;
        };
        var validations = 0;
        rig.Pipeline.Validation.Behavior = _ =>
            Interlocked.Increment(ref validations) == 2
                ? new(false, "a.cs(1,1): error CS1002: ; expected", 10, ExecutedTests: 10)
                : new(true, "host verified", 10, ExecutedTests: 10);
        await rig.ProcessAsync();
        await rig.ProcessAsync();
        var round = await rig.RoundAsync();
        Assert.True(round.Published);
        using var scope = rig.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.NotEmpty(await db.RepairAttempts.ToArrayAsync());
        Assert.True(rig.Pipeline.Cli.Calls.Count >= 2);
        Assert.All(await db.AgentRuns.ToArrayAsync(), r => Assert.Equal(round.Id, r.ReviewRoundId));
        Assert.All(rig.Pipeline.BudgetGuard.Contexts, c => Assert.Equal(round.Id, c.ReviewRoundId));
    }

    [Fact]
    public async Task Fix_waits_for_own_approval_then_appends_one_commit_replies_once_and_keeps_parent_completed()
    {
        using var rig = new ReviewTestRig();
        await rig.ProcessAsync();
        var round = await rig.RoundAsync();
        Assert.Equal(ReviewRoundState.AwaitingApproval, round.State);
        Assert.Empty(rig.Host.Pushes);
        Assert.Equal(rig.Head, rig.Host.Head);
        await rig.ApproveAsync();
        await rig.ProcessAsync();
        await rig.ProcessAsync();
        round = await rig.RoundAsync();
        Assert.Equal(ReviewRoundState.Completed, round.State);
        Assert.True(round.Published);
        Assert.Single(rig.Host.Pushes);
        Assert.Single(rig.Host.Replies);
        Assert.Contains(round.CommitSha!, rig.Host.Replies.Single().Value);
        Assert.Equal(new[] { "alice" }, rig.Host.Reviewers);
        Assert.Equal(
            "1",
            GitTestHelper
                .Git(rig.Repository, "rev-list", "--count", rig.Head + ".." + rig.Host.Head)
                .Trim()
        );
        Assert.StartsWith(
            "fix(review):",
            GitTestHelper.Git(rig.Repository, "log", "-1", "--format=%s", rig.Host.Head)
        );
        using var scope = rig.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(WorkRequestStatus.Completed, (await db.WorkRequests.SingleAsync()).Status);
        Assert.All(
            await db.AgentRuns.ToArrayAsync(),
            r =>
            {
                Assert.Equal(round.Id, r.ReviewRoundId);
                Assert.Equal("ReviewFix", r.RunKind);
            }
        );
        Assert.All(rig.Pipeline.BudgetGuard.Contexts, c => Assert.Equal(round.Id, c.ReviewRoundId));
        Assert.Empty(await db.CandidateRuns.ToArrayAsync()); // Best-of-N enabled in the rig; review always runs one path.
        Assert.Empty(
            Directory.GetDirectories(
                rig.Temp.Sub("workspaces"),
                "*.live",
                SearchOption.AllDirectories
            )
        );
    }

    [Fact]
    public async Task Lost_push_acknowledgement_reconciles_persisted_sha_without_AI_or_second_push()
    {
        using var rig = new ReviewTestRig(false);
        await rig.ProcessAsync();
        var calls = rig.Pipeline.Cli.Calls.Count;
        rig.Host.ThrowAfterPush = true;
        await Assert.ThrowsAsync<IOException>(rig.ProcessAsync);
        var uncertain = await rig.RoundAsync();
        Assert.Equal(ReviewRoundState.Publishing, uncertain.State);
        Assert.Equal(rig.Host.Head, uncertain.CommitSha);
        await rig.ProcessAsync();
        Assert.True((await rig.RoundAsync()).Published);
        Assert.Equal(calls, rig.Pipeline.Cli.Calls.Count);
        Assert.Single(rig.Host.Pushes);
        Assert.Single(rig.Host.Replies);
    }

    [Fact]
    public async Task Human_head_advance_after_approval_stops_without_overwrite_or_second_implementation()
    {
        using var rig = new ReviewTestRig();
        await rig.ProcessAsync();
        await rig.ApproveAsync();
        var calls = rig.Pipeline.Cli.Calls.Count;
        GitTestHelper.Git(rig.Repository, "checkout", ReviewTestRig.Branch);
        File.AppendAllText(Path.Combine(rig.Repository, "README.md"), "human edit\n");
        GitTestHelper.Git(rig.Repository, "add", "README.md");
        GitTestHelper.Git(rig.Repository, "commit", "-m", "human");
        var human = rig.Host.Head;
        await rig.ProcessAsync();
        Assert.Equal(human, rig.Host.Head);
        Assert.Empty(rig.Host.Pushes);
        Assert.Equal(calls, rig.Pipeline.Cli.Calls.Count);
        Assert.Contains("head changed", (await rig.RoundAsync()).Outcome);
    }

    [Theory]
    [InlineData("validation")]
    [InlineData("counts")]
    [InlineData("policy")]
    public async Task Agent_success_claim_cannot_bypass_actual_validation_counts_or_policy(
        string failure
    )
    {
        using var rig = new ReviewTestRig(
            false,
            failure == "policy" ? new() { ["Guardrails:DeniedPaths:0"] = "src/**" } : null
        );
        var validations = 0;
        if (failure == "validation")
            rig.Pipeline.Validation.Behavior = _ =>
                new(false, "error CS1002", 10, ExecutedTests: 10);
        if (failure == "counts")
            rig.Pipeline.Validation.Behavior = _ =>
                Interlocked.Increment(ref validations) % 2 == 1
                    ? new(true, "baseline", 10, ExecutedTests: 10)
                    : new(true, "fewer tests", 1, ExecutedTests: 1);
        await rig.ProcessAsync();
        await rig.ProcessAsync();
        Assert.Empty(rig.Host.Pushes);
        Assert.Equal(rig.Head, rig.Host.Head);
        Assert.False((await rig.RoundAsync()).Published);
        Assert.Null((await rig.RoundAsync()).Snapshot);
    }

    [Fact]
    public async Task Unavailable_baseline_sandbox_stops_before_any_AI()
    {
        using var rig = new ReviewTestRig(false);
        rig.Pipeline.Validation.Behavior = _ => new(false, "no sandbox", EnvironmentFailure: true);
        await rig.ProcessAsync();
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Empty(rig.Host.Pushes);
    }

    [Fact]
    public async Task Ack_question_and_infrastructure_are_one_time_responses_without_round_or_AI()
    {
        using var rig = new ReviewTestRig(false);
        rig.Host.Items.Clear();
        rig.Host.Items.Add(new("comment:1", 1, "comment", "alice", "LGTM"));
        rig.Host.Items.Add(new("comment:2", 2, "comment", "alice", "Why is this needed?"));
        rig.Host.Items.Add(
            new(
                "check:3:" + rig.Head,
                3,
                "check",
                "",
                "runner unavailable",
                HeadSha: rig.Head,
                Conclusion: "failure",
                App: "github-actions"
            )
        );
        await rig.ProcessAsync();
        await rig.ProcessAsync();
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Equal(2, rig.Host.Replies.Count);
        using var scope = rig.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.ReviewRounds.ToArrayAsync());
        Assert.Equal(3, await db.ReviewReceipts.CountAsync());
    }

    [Fact]
    public async Task Trusted_test_failure_uses_CiFailure_lineage_and_same_branch()
    {
        using var rig = new ReviewTestRig(false);
        rig.Host.Items.Clear();
        rig.Host.Items.Add(
            new(
                "check:3:" + rig.Head,
                3,
                "check",
                "",
                "test assertion failed",
                HeadSha: rig.Head,
                Conclusion: "failure",
                App: "github-actions"
            )
        );
        await rig.ProcessAsync();
        await rig.ProcessAsync();
        Assert.True((await rig.RoundAsync()).Published);
        Assert.Equal("CiFailure", (await rig.RoundAsync()).TriggerKind);
        using var scope = rig.Scope();
        Assert.All(
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().AgentRuns.ToArrayAsync(),
            r => Assert.Equal("CiFailure", r.RunKind)
        );
    }

    [Fact]
    public async Task Revoked_writer_permission_prevents_publication_of_prepared_diff()
    {
        using var rig = new ReviewTestRig();
        await rig.ProcessAsync();
        await rig.ApproveAsync();
        rig.Host.Denied.Add("alice");
        await rig.ProcessAsync();
        Assert.Empty(rig.Host.Pushes);
        Assert.Equal(rig.Head, rig.Host.Head);
    }

    [Fact]
    public async Task Cancel_prepared_round_does_not_rerun_AI_or_publish()
    {
        using var rig = new ReviewTestRig();
        await rig.ProcessAsync();
        var round = await rig.RoundAsync();
        var calls = rig.Pipeline.Cli.Calls.Count;
        using (var scope = rig.Scope())
            await scope
                .ServiceProvider.GetRequiredService<IReviewRoundService>()
                .CancelAsync(rig.RequestId, round.Id, "maintainer", "test", default);
        await rig.ProcessAsync();
        Assert.Equal(calls, rig.Pipeline.Cli.Calls.Count);
        Assert.Empty(rig.Host.Pushes);
        Assert.Equal("Cancelled", (await rig.RoundAsync()).Outcome);
    }

    [Fact]
    public async Task Three_completed_rounds_stop_further_AI_and_dedupe_limit_reply()
    {
        using var rig = new ReviewTestRig(false);
        using (var scope = rig.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var work = await db.WorkRequests.SingleAsync();
            for (var i = 1; i <= 3; i++)
            {
                var r = ReviewRound.Create(
                    work.TenantId,
                    work.Id,
                    i,
                    "ReviewFix",
                    ReviewTestRig.Branch,
                    rig.Head,
                    "main",
                    "[]",
                    3,
                    DateTime.UtcNow
                );
                r.Report("Previous round", DateTime.UtcNow);
                r.Finish(0, false, DateTime.UtcNow);
                db.ReviewRounds.Add(r);
            }
            await db.SaveChangesAsync();
        }
        await rig.ProcessAsync();
        await rig.ProcessAsync();
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Single(rig.Host.Replies);
        Assert.Contains("round limit", rig.Host.Replies.Single().Value);
        using var check = rig.Scope();
        Assert.Equal(
            3,
            await check.ServiceProvider.GetRequiredService<AppDbContext>().ReviewRounds.CountAsync()
        );
    }

    [Fact]
    public async Task Expired_running_lease_reports_interruption_without_replaying_paid_invocation()
    {
        using var rig = new ReviewTestRig(false);
        using (var scope = rig.Scope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ReviewRoundStore>();
            var work = (await store.ParentAsync(rig.RequestId, default))!;
            var collected = (
                await scope
                    .ServiceProvider.GetRequiredService<IReviewFeedbackCollector>()
                    .CollectAsync(work, default)
            )!;
            var round = (
                await store.AdmitAsync(
                    work,
                    collected,
                    scope
                        .ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<FollowUpPolicy>>()
                        .Value,
                    default
                )
            )!;
            round.Claim("crashed", DateTime.UtcNow.AddMinutes(-5), TimeSpan.FromMinutes(2));
            await store.SaveAsync(default);
        }
        await rig.ProcessAsync();
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Contains("Interrupted", (await rig.RoundAsync()).Outcome);
    }
}
