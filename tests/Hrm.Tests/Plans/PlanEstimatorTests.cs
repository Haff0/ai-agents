using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Plans;
using Hrm.Application.Features.Preview;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 7: ước tính chi phí, thời gian và hạn mức của cả DAG (không gọi AI).</summary>
public sealed class PlanEstimatorTests
{
    private sealed class FixedCosts : ICostCalculator
    {
        public CostResult Calculate(string cli, string model, long? i, long? o) =>
            throw new NotSupportedException();

        public decimal EstimateRun(string cli, string model, ModelTier tier) => 1m;

        public CliBilling BillingOf(string cli) => throw new NotSupportedException();

        public bool IsPriced(string model) => true;
    }

    private sealed class FixedRouter(int timeoutMinutes = 10) : IPreviewRouter
    {
        public RoutingDecision Preview(RoutingInput input, ModelTier? floor = null) =>
            new(
                floor ?? ModelTier.T1,
                RoutingSource.Rule,
                "m",
                "claude",
                ["rule"],
                null,
                timeoutMinutes
            );
    }

    private sealed class Reader(params string[] warnings) : IPreviewBudgetReader
    {
        public Task<IReadOnlyList<string>> WarningsAsync(
            Guid projectId,
            decimal estimatedMax,
            int runs,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<string>>(warnings);
    }

    private static WorkPackage Pkg(
        string id,
        string[]? deps = null,
        string role = "implementer",
        int timeout = 10
    ) =>
        new(
            id,
            "p",
            id,
            role,
            "T1",
            null,
            deps ?? [],
            [$"src/{id}/**"],
            [],
            $"ai/p/{id}",
            timeout,
            "# x"
        );

    private static PlanEstimator Estimator(IPreviewBudgetReader? reader = null) =>
        new(new CostEstimator(new FixedCosts(), new FixedRouter()), new FixedRouter(), reader);

    [Fact]
    public async Task Totals_include_review_runs_and_use_the_estimate_band()
    {
        // 3 package, mỗi cái ước tính trung tâm 1 USD -> dải 0.6..1.4, nhân 2 vì có review.
        var e = await Estimator()
            .EstimateAsync(
                [Pkg("A"), Pkg("B", ["A"]), Pkg("C", ["B"])],
                null,
                3,
                Guid.NewGuid(),
                10m,
                20,
                default
            );
        Assert.Equal(3.6m, e.CostMin);
        Assert.Equal(8.4m, e.CostMax);
        Assert.Equal(6, e.ExpectedRuns);
        Assert.Equal("estimate (±40%)", e.Label);
        Assert.Contains(e.Warnings, w => w.Contains("estimates"));
    }

    [Fact]
    public async Task Critical_path_and_wall_time_respect_dependencies_and_parallelism()
    {
        // A -> C, B -> C; A và B độc lập, mỗi package ước tính ~10 phút (tối đa).
        var packages = new[] { Pkg("A"), Pkg("B"), Pkg("C", ["A", "B"]) };
        var wide = await Estimator()
            .EstimateAsync(packages, null, 2, Guid.NewGuid(), 100m, 100, default);
        var narrow = await Estimator()
            .EstimateAsync(packages, null, 1, Guid.NewGuid(), 100m, 100, default);
        Assert.Equal(wide.MinutesCriticalMax * 3 / 2, narrow.MinutesWallMax);
        Assert.Equal(wide.MinutesCriticalMax, wide.MinutesWallMax);
        Assert.True(wide.MinutesCriticalMin <= wide.MinutesCriticalMax);
    }

    [Fact]
    public async Task Run_limit_and_budget_overruns_are_reported_without_failing()
    {
        var e = await Estimator(new Reader("project monthly budget is nearly used"))
            .EstimateAsync([Pkg("A"), Pkg("B", ["A"])], null, 3, Guid.NewGuid(), 1m, 2, default);
        Assert.Contains(e.Warnings, w => w.Contains("run limit"));
        Assert.Contains(e.Warnings, w => w.Contains("exceeds the plan run budget"));
        Assert.Contains(e.Warnings, w => w.Contains("nearly used"));
    }

    [Fact]
    public async Task Read_only_roles_are_not_doubled()
    {
        var e = await Estimator()
            .EstimateAsync([Pkg("R", role: "reviewer")], null, 1, Guid.NewGuid(), 10m, 10, default);
        Assert.Equal(1, e.ExpectedRuns);
        Assert.Equal(0.6m, e.CostMin);
    }

    [Fact]
    public async Task Unreadable_budget_state_adds_a_warning()
    {
        var e = await Estimator(new ThrowingReader())
            .EstimateAsync([Pkg("A")], null, 1, Guid.NewGuid(), 10m, 10, default);
        Assert.Contains(e.Warnings, w => w.Contains("could not be read"));
    }

    private sealed class ThrowingReader : IPreviewBudgetReader
    {
        public Task<IReadOnlyList<string>> WarningsAsync(
            Guid projectId,
            decimal estimatedMax,
            int runs,
            CancellationToken ct
        ) => throw new InvalidOperationException("db down");
    }

    [Theory]
    [InlineData(null, 10, null)]
    [InlineData(0.0, 10, null)]
    [InlineData(5.0, null, null)]
    [InlineData(5.0, 0, null)]
    [InlineData(50.0, 10, 20.0)]
    public void Budget_is_mandatory_and_bounded_by_the_project_quota(
        double? usd,
        int? runs,
        double? quota
    ) =>
        Assert.Throws<PlanBudgetException>(() =>
            PlanEstimator.ValidateBudget(
                usd is null ? null : (decimal)usd,
                runs,
                quota is null ? null : (decimal)quota
            )
        );

    [Fact]
    public void Budget_within_quota_is_accepted() => PlanEstimator.ValidateBudget(5m, 10, 20m);
}
