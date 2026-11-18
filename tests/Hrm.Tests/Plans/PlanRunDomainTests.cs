using Hrm.Domain.Plans;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 1: máy trạng thái PlanRun, DAG bất biến, PackageRun và nhật ký sự kiện.</summary>
public sealed class PlanRunDomainTests
{
    private static readonly DateTime Now = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();

    internal static PlanRun NewRun(decimal budget = 10m) =>
        PlanRun.Create(
            Tenant,
            Project,
            "055-demo",
            PlanSourceKind.Repo,
            "abc123",
            "deadbeef",
            "main",
            "alice",
            budget,
            20,
            Now
        );

    internal static PlanRun ApprovedRun(out string hash)
    {
        var run = NewRun();
        var dag = Dag(run, 1, "[{\"id\":\"A\"}]");
        hash = dag.Hash;
        run.SetDagVersion(1, Now);
        run.SubmitForApproval(Now);
        run.Approve("bob", hash, hash, Now);
        return run;
    }

    internal static PlanRunDag Dag(PlanRun run, int version, string packages) =>
        PlanRunDag.Create(Tenant, run.Id, version, packages, "[]", "{}", PlanDagOrigin.Rules, Now);

    [Fact]
    public void Create_requires_a_positive_budget_and_run_limit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NewRun(0m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PlanRun.Create(
                Tenant,
                Project,
                "p",
                PlanSourceKind.Content,
                "h",
                null,
                "main",
                "alice",
                1m,
                0,
                Now
            )
        );
    }

    [Fact]
    public void Happy_path_reaches_completed()
    {
        var run = ApprovedRun(out var hash);
        Assert.Equal(PlanRunState.Approved, run.State);
        run.Start(hash, Now);
        run.BeginIntegration(Now);
        run.Complete("https://example.com/pr/1", Now);
        Assert.Equal(PlanRunState.Completed, run.State);
        Assert.True(run.IsTerminal);
        Assert.Equal("https://example.com/pr/1", run.PullRequestUrl);
    }

    [Theory]
    [InlineData(PlanRunState.Draft, PlanRunState.Running)]
    [InlineData(PlanRunState.Draft, PlanRunState.Completed)]
    [InlineData(PlanRunState.AwaitingApproval, PlanRunState.Running)]
    [InlineData(PlanRunState.Approved, PlanRunState.Integrating)]
    [InlineData(PlanRunState.Completed, PlanRunState.Running)]
    [InlineData(PlanRunState.Failed, PlanRunState.Draft)]
    [InlineData(PlanRunState.Cancelled, PlanRunState.Approved)]
    public void Invalid_transitions_are_rejected(PlanRunState from, PlanRunState to) =>
        Assert.False(PlanRunStates.CanTransition(from, to));

    [Fact]
    public void Creator_cannot_approve_and_hash_must_match()
    {
        var run = NewRun();
        var dag = Dag(run, 1, "[1]");
        run.SetDagVersion(1, Now);
        run.SubmitForApproval(Now);
        Assert.Throws<InvalidOperationException>(() =>
            run.Approve("ALICE", dag.Hash, dag.Hash, Now)
        );
        Assert.Throws<InvalidOperationException>(() => run.Approve("bob", "stale", dag.Hash, Now));
        Assert.Equal(PlanRunState.AwaitingApproval, run.State);
    }

    [Fact]
    public void Cannot_submit_without_a_dag_or_start_without_approval()
    {
        var run = NewRun();
        Assert.Throws<InvalidOperationException>(() => run.SubmitForApproval(Now));
        Assert.Throws<InvalidOperationException>(() => run.Start("x", Now));
    }

    [Fact]
    public void Start_rejects_a_snapshot_that_differs_from_the_approved_one()
    {
        var run = ApprovedRun(out _);
        Assert.Throws<InvalidOperationException>(() => run.Start("other-hash", Now));
        Assert.Equal(PlanRunState.Approved, run.State);
    }

    [Fact]
    public void Editing_the_dag_after_submit_revokes_approval()
    {
        var run = NewRun();
        run.SetDagVersion(1, Now);
        run.SubmitForApproval(Now);
        run.SetDagVersion(2, Now);
        Assert.Equal(PlanRunState.Draft, run.State);
        Assert.Null(run.ApprovedSnapshotHash);
        Assert.Throws<ArgumentException>(() => run.SetDagVersion(5, Now));
    }

    [Fact]
    public void Dag_cannot_change_once_approved()
    {
        var run = ApprovedRun(out _);
        Assert.Throws<InvalidOperationException>(() => run.SetDagVersion(2, Now));
    }

    [Fact]
    public void Replan_requires_a_new_approval_before_running_again()
    {
        var run = ApprovedRun(out var hash);
        run.Start(hash, Now);
        run.BeginReplan(2, Now);
        Assert.Equal(PlanRunState.AwaitingApproval, run.State);
        Assert.Equal(2, run.DagVersion);
        Assert.Equal(1, run.ReplanCount);
        Assert.Null(run.ApprovedSnapshotHash);
    }

    [Fact]
    public void Pause_and_resume_round_trip()
    {
        var run = ApprovedRun(out var hash);
        run.Start(hash, Now);
        run.Pause("BudgetExhausted", Now);
        Assert.Equal(PlanRunState.Paused, run.State);
        Assert.Equal("BudgetExhausted", run.PauseReason);
        run.Resume(Now);
        Assert.Equal(PlanRunState.Running, run.State);
        Assert.Null(run.PauseReason);
    }

    [Fact]
    public void Budget_is_enforced_through_HasBudgetFor()
    {
        var run = NewRun(5m);
        run.AddCost(4m, Now);
        Assert.True(run.HasBudgetFor(1m));
        Assert.False(run.HasBudgetFor(1.01m));
        Assert.Throws<ArgumentOutOfRangeException>(() => run.AddCost(-1m, Now));
    }

    [Fact]
    public void Lease_is_exclusive_until_it_expires()
    {
        var run = NewRun();
        Assert.True(run.TryAcquireLease("w1", TimeSpan.FromMinutes(1), Now));
        Assert.False(run.TryAcquireLease("w2", TimeSpan.FromMinutes(1), Now.AddSeconds(30)));
        Assert.True(run.TryAcquireLease("w1", TimeSpan.FromMinutes(1), Now.AddSeconds(30)));
        Assert.True(run.TryAcquireLease("w2", TimeSpan.FromMinutes(1), Now.AddMinutes(5)));
        Assert.True(run.LeaseHeldBy("w2", Now.AddMinutes(5)));
    }

    [Fact]
    public void Terminal_transitions_release_the_lease()
    {
        var run = NewRun();
        run.TryAcquireLease("w1", TimeSpan.FromMinutes(1), Now);
        run.Cancel(Now);
        Assert.Null(run.LeaseOwner);
        Assert.Equal(PlanRunState.Cancelled, run.State);
    }

    [Fact]
    public void Pull_request_can_be_linked_only_once()
    {
        var run = NewRun();
        run.SetPullRequest("https://example.com/pr/1", Now);
        Assert.Throws<InvalidOperationException>(() =>
            run.SetPullRequest("https://example.com/pr/2", Now)
        );
    }

    [Fact]
    public void Dag_hash_is_stable_and_content_addressed()
    {
        var run = NewRun();
        var a = Dag(run, 1, "[{\"id\":\"A\"}]");
        var b = Dag(run, 2, "[{\"id\":\"A\"}]");
        var c = Dag(run, 3, "[{\"id\":\"B\"}]");
        Assert.Equal(a.Hash, b.Hash);
        Assert.NotEqual(a.Hash, c.Hash);
        Assert.Equal(64, a.Hash.Length);
    }

    [Fact]
    public void Dag_requires_valid_version_and_json()
    {
        var run = NewRun();
        Assert.Throws<ArgumentOutOfRangeException>(() => Dag(run, 0, "[]"));
        Assert.Throws<ArgumentException>(() => Dag(run, 1, ""));
    }

    [Fact]
    public void PackageRun_lifecycle_and_idempotent_finality()
    {
        var pr = PackageRun.Create(Tenant, Guid.NewGuid(), "A", Now);
        pr.Start("T2", "claude", "ai/p/A", Now);
        Assert.Equal(1, pr.Attempts);
        Assert.Throws<InvalidOperationException>(() => pr.Skip(Now));
        pr.Finish(PackageRunState.Accepted, Guid.NewGuid(), "{}", "approved", 0.5m, Now);
        pr.MarkMerged();
        Assert.True(pr.IsFinal);
        Assert.True(pr.Merged);
        Assert.Throws<InvalidOperationException>(() => pr.Requeue());
        pr.Cancel(Now);
        Assert.Equal(PackageRunState.Accepted, pr.State);
    }

    [Fact]
    public void PackageRun_retry_after_failure_counts_attempts_and_cost()
    {
        var pr = PackageRun.Create(Tenant, Guid.NewGuid(), "B", Now);
        pr.Start(null, null, null, Now);
        pr.Finish(PackageRunState.Failed, null, null, null, 0.25m, Now);
        pr.Start(null, null, null, Now);
        pr.Finish(PackageRunState.Rejected, null, null, null, 0.25m, Now);
        Assert.Equal(2, pr.Attempts);
        Assert.Equal(0.5m, pr.CostUsd);
        Assert.Throws<InvalidOperationException>(() => pr.MarkMerged());
    }

    [Fact]
    public void Event_validates_sequence_and_size()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PlanRunEvent.Create(Tenant, Guid.NewGuid(), 0, "k", null, "{}", Now)
        );
        Assert.Throws<ArgumentException>(() =>
            PlanRunEvent.Create(
                Tenant,
                Guid.NewGuid(),
                1,
                "k",
                null,
                new string('x', PlanRunEvent.MaxDataLength + 1),
                Now
            )
        );
        var ev = PlanRunEvent.Create(Tenant, Guid.NewGuid(), 1, "package.started", "A", "{}", Now);
        Assert.Equal("A", ev.PackageId);
    }
}
