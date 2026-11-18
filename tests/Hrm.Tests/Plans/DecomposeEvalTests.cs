using Hrm.Evals;
using Hrm.Tests.Routing;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 6: eval chất lượng bộ chia việc (offline, không gọi AI).</summary>
public sealed class DecomposeEvalTests
{
    private static string Cases => Path.Combine(RepoRoot.Path(), "evals", "decompose");

    [Fact]
    public void Reference_solutions_score_100_and_empty_answers_score_0()
    {
        foreach (var c in EvalDecompose.Load(Cases))
        {
            Assert.Equal(100, EvalDecompose.Grade(c, "reference", c.Reference).Score);
            Assert.Equal(0, EvalDecompose.Grade(c, "empty", []).Score);
        }
    }

    [Fact]
    public void Rule_decomposer_meets_the_stored_baseline()
    {
        var scores = EvalDecompose.RunRules(EvalDecompose.Load(Cases));
        Assert.NotEmpty(scores);
        Assert.All(
            scores,
            s => Assert.True(s.Score == 100, $"{s.CaseId}: {string.Join("; ", s.Failures)}")
        );
    }

    [Fact]
    public void A_dag_that_drops_a_required_dependency_loses_points()
    {
        var c = EvalDecompose.Load(Cases).First(x => x.Id == "decompose-01-sequential");
        var broken = c.Reference.Select(p => p with { DependsOn = [] }).ToList();
        // Cạnh bị bỏ nên hai package có thể song song; các phạm vi không chồng nhau nhưng thiếu phụ thuộc bắt buộc.
        var score = EvalDecompose.Grade(c, "broken", broken);
        Assert.True(score.Score < 100);
        Assert.Contains(score.Failures, f => f.StartsWith("dependencies"));
    }

    [Fact]
    public void Runner_returns_zero_when_everything_meets_the_baseline()
    {
        var output = Path.Combine(Path.GetTempPath(), "decompose-" + Guid.NewGuid().ToString("N"));
        try
        {
            var code = EvalDecompose.Run(
                Cases,
                output,
                Path.Combine(RepoRoot.Path(), "evals", "baseline-decompose.json")
            );
            Assert.Equal(0, code);
            Assert.True(File.Exists(Path.Combine(output, "decompose-report.json")));
        }
        finally
        {
            if (Directory.Exists(output))
                Directory.Delete(output, true);
        }
    }
}
