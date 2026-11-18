using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Candidates;
using Hrm.Application.Features.Dispatch;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;
using Hrm.Tests.Dispatch;

namespace Hrm.Tests.Candidates;

public sealed class CandidatePolicyScoreTests
{
    internal static RoutingDecision Decision(int complexity = 3) =>
        new(
            ModelTier.T2,
            RoutingSource.Triage,
            "claude-sonnet-5-5",
            "claude",
            [],
            new(complexity, ModelTier.T2, "high", false, 1, []),
            15
        );

    internal static CandidateScore Green => new(true, true, false, 10, 10, 10, 10, 0, 10, 0.1m);

    internal static CandidateResult Result(int index, CandidateScore score) =>
        new(
            Guid.NewGuid(),
            index,
            new("P", PackageOutcomeStatus.Accepted, null, null, "T2", 1, $"branch-{index}"),
            score,
            "Qualified",
            "verified"
        );

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Invalid_counts_are_rejected_by_parser_and_host(int count)
    {
        Assert.False(
            WorkPackageParser.Parse(Pkg.FrontMatter(extra: $"candidates: {count}"), "p.md").Ok
        );
        Assert.Throws<ArgumentException>(() =>
            new CandidatePolicy().Count(Pkg.Make("P") with { Candidates = count }, Decision())
        );
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Package_count_round_trips(int count)
    {
        var parsed = WorkPackageParser.Parse(
            Pkg.FrontMatter(extra: $"candidates: {count}"),
            "p.md"
        );
        Assert.True(parsed.Ok);
        Assert.Equal(count, parsed.Package!.Candidates);
    }

    [Fact]
    public void Disabled_policy_is_opt_in_and_auto_trigger_needs_complexity_four()
    {
        var policy = new CandidatePolicy();
        Assert.Equal(1, policy.Count(Pkg.Make("P"), Decision(5)));
        Assert.Throws<InvalidOperationException>(() =>
            policy.Count(Pkg.Make("P") with { Candidates = 3 }, Decision())
        );
        policy.Enabled = true;
        policy.AutoOnComplexity = true;
        Assert.Equal(1, policy.Count(Pkg.Make("P"), Decision(3)));
        Assert.Equal(3, policy.Count(Pkg.Make("P"), Decision(4)));
        policy.MaxCandidates = 2;
        Assert.Equal(2, policy.Count(Pkg.Make("P") with { Candidates = 3 }, Decision()));
        policy.MaxCandidates = 4;
        Assert.Throws<ArgumentException>(policy.Validate);
    }

    [Theory]
    [InlineData("build")]
    [InlineData("review")]
    [InlineData("guard")]
    [InlineData("total")]
    [InlineData("executed")]
    [InlineData("missing-baseline")]
    public void Untrustworthy_green_claims_never_win(string kind)
    {
        var bad = kind switch
        {
            "build" => Green with { BuildAndTestsPassed = false },
            "review" => Green with { ReviewAccepted = false },
            "guard" => Green with { GuardrailViolation = true },
            "total" => Green with { TotalTests = 9 },
            "executed" => Green with { ExecutedTests = 9 },
            _ => Green with { BaselineTests = 0 },
        };
        var selection = new CandidateScorer().Select([Result(1, bad)]);
        Assert.Null(selection.Winner);
        Assert.Contains("No candidate", selection.Reason);
    }

    [Theory]
    [InlineData("skipped")]
    [InlineData("lint")]
    [InlineData("diff")]
    [InlineData("cost")]
    [InlineData("unknown-cost")]
    [InlineData("index")]
    public void Fixed_priority_overrides_lower_priority_advantages(string criterion)
    {
        var other = criterion switch
        {
            "skipped" => Green with { TotalTests = 11, LintErrors = 0, DiffLines = 0, CostUsd = 0 },
            "lint" => Green with { LintErrors = 1, DiffLines = 0, CostUsd = 0 },
            "diff" => Green with { DiffLines = 11, CostUsd = 0 },
            "cost" => Green with { CostUsd = 0.2m },
            "unknown-cost" => Green with { CostUsd = null },
            _ => Green,
        };
        var preferred = Result(1, Green);
        var selection = new CandidateScorer().Select([Result(2, other), preferred]);
        Assert.Equal(preferred.Id, selection.Winner!.Id);
        Assert.Single(selection.Candidates.Where(c => c.Verdict == "Selected"));
    }

    [Fact]
    public void Shorter_invocation_does_not_shorten_group_budget_expiry()
    {
        var now = DateTime.UtcNow;
        var budget = Budget.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            BudgetScope.Request,
            "request",
            now
        );
        Assert.True(budget.TryReserve(1, 10, null, now, TimeSpan.FromHours(2)).Reserved);
        Assert.True(
            budget.TryReserve(1, 10, null, now.AddMinutes(1), TimeSpan.FromMinutes(5)).Reserved
        );
        Assert.Equal(now.AddHours(2), budget.ReservedUntilUtc);
        budget.Release(1, now.AddMinutes(2));
        Assert.Equal(1m, budget.ReservedUsd);
    }

    [Fact]
    public void Domain_rejects_out_of_range_and_secret_diagnostics_can_be_purged()
    {
        Assert.Throws<ArgumentException>(() =>
            CandidateRun.Start(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "P",
                4,
                "claude",
                "model"
            )
        );
        var row = CandidateRun.Start(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "P",
            1,
            "claude",
            "model"
        );
        row.Complete("Selected", "private reason", "{}", 0.1m, null, null);
        row.PurgeReason();
        Assert.Null(row.Reason);
        Assert.Equal(0.1m, row.CostUsd);
        Assert.Equal("Selected", row.Verdict);
    }
}
