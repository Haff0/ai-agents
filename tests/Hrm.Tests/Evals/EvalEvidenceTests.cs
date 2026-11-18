using Hrm.Application.Abstractions.Routing;
using Hrm.Evals;

namespace Hrm.Tests.Evals;

public sealed class EvalEvidenceTests
{
    private static EvalSample Sample(string id, string tier, bool accepted, bool valid = true) =>
        new(
            "variant",
            1,
            new EvalResult(
                id,
                "cli",
                "model",
                tier,
                "v1",
                true,
                100,
                1,
                1,
                1,
                0.1m,
                1,
                new(true, true, true, true),
                null
            )
            {
                Judge = new("other", "v1", valid, accepted, 100, 100, 100, 1, 1, 1, 0.01m, null),
            }
        );

    [Fact]
    public void Comparison_includes_judge_cost_and_leaves_missing_stage_cost_unknown()
    {
        var sample = Sample("a", "T2", true);
        var summary = Assert.Single(EvalComparison.Summarize(new[] { sample }));
        Assert.Equal(0.11m, summary.TotalCostUsd);
        Assert.Equal(2, summary.TotalInputTokens);
        var missing = sample with
        {
            Result = sample.Result with { Judge = sample.Result.Judge! with { CostUsd = null } },
        };
        Assert.Null(Assert.Single(EvalComparison.Summarize(new[] { missing })).TotalCostUsd);
    }

    [Fact]
    public void Router_report_separates_exact_under_and_over_labels()
    {
        var report = EvalEvidence.Routing(
            new[] { Sample("a", "T1", true), Sample("b", "T1", true), Sample("c", "T3", true) },
            new Dictionary<string, ModelTier>
            {
                ["a"] = ModelTier.T1,
                ["b"] = ModelTier.T2,
                ["c"] = ModelTier.T2,
            }
        );
        Assert.Equal(3, report.Runs);
        Assert.Equal(1, report.Exact);
        Assert.Equal(1, report.Under);
        Assert.Equal(1, report.Over);
    }

    [Fact]
    public void Judge_calibration_requires_all_labels_and_sufficient_real_comparisons()
    {
        var labels = new[]
        {
            new HumanEvalLabel("a", "variant", true),
            new HumanEvalLabel("b", "variant", false),
        };
        var samples = new[] { Sample("a", "T2", true), Sample("b", "T2", true) };
        var insufficient = EvalEvidence.Calibrate(samples, labels);
        Assert.False(insufficient.Sufficient);
        Assert.False(insufficient.Passed);
        var disagreed = EvalEvidence.Calibrate(samples, labels, 2, 0.8m);
        Assert.Equal(0.5m, disagreed.Agreement);
        Assert.False(disagreed.Passed);
        var missing = EvalEvidence.Calibrate(new[] { Sample("a", "T2", true, false) }, labels, 1);
        Assert.Equal(0, missing.ComparedCases);
        Assert.Null(missing.Agreement);
        Assert.False(missing.Passed);
    }

    [Fact]
    public void Synthetic_or_incomplete_experiments_never_produce_tier_recommendations()
    {
        var dir = Path.Combine(Path.GetTempPath(), "eval-evidence-" + Guid.NewGuid().ToString("N"));
        var samples = Enumerable.Range(1, 3).Select(_ => Sample("a", "T2", true)).ToArray();
        try
        {
            EvalEvidence.WriteRouting(
                dir,
                samples,
                new Dictionary<string, ModelTier> { ["a"] = ModelTier.T2 },
                true
            );
            Assert.Contains(
                "Insufficient live evidence",
                File.ReadAllText(Path.Combine(dir, "recommendations.md"))
            );
            EvalEvidence.WriteRouting(
                dir,
                samples,
                new Dictionary<string, ModelTier> { ["a"] = ModelTier.T2 },
                false,
                completed: false
            );
            Assert.Contains(
                "Insufficient live evidence",
                File.ReadAllText(Path.Combine(dir, "recommendations.md"))
            );
            EvalEvidence.WriteRouting(
                dir,
                samples,
                new Dictionary<string, ModelTier> { ["a"] = ModelTier.T2 },
                false
            );
            Assert.Contains(
                "lowest observed cost",
                File.ReadAllText(Path.Combine(dir, "recommendations.md"))
            );
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
