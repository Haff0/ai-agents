using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Evals;
using Hrm.Infrastructure.Routing;
using Hrm.Tests.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Evals;

public sealed class GoldenCaseTests
{
    private sealed class Triage : IComplexityTriage
    {
        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult<TriageResult?>(null);
    }

    private sealed class Alternative(EvalCase c) : IAiCliRunner
    {
        public async Task<AiCliResult> RunAsync(AiCliRequest req, CancellationToken ct)
        {
            var result = await new GoldenFixtureRunner(c).RunAsync(req, ct);
            File.AppendAllText(
                Path.Combine(req.WorkDir, "src/task.py"),
                "\n# Equivalent implementation formatting is allowed.\n"
            );
            return result;
        }
    }

    [Fact]
    public void Golden_suite_has_real_code_in_both_languages_and_multiple_difficulties()
    {
        var cases = EvalCaseLoader.LoadAll(Path.Combine(RepoRoot.Path(), "evals/golden"));
        Assert.True(cases.Count >= 20);
        Assert.Contains(cases, c => c.ExpectedFiles.Keys.Any(p => p.EndsWith(".cs")));
        Assert.Contains(cases, c => c.ExpectedFiles.Keys.Any(p => p.EndsWith(".py")));
        Assert.Contains(cases, c => c.Id == "add-tests");
        Assert.Equal(4, cases.Select(c => c.ExpectedTier).Distinct().Count());
        Assert.All(cases, c => Assert.Equal("behavior", c.ExpectationMode));
        Assert.Equal(
            cases.Count,
            EvalReports
                .LoadBaseline(Path.Combine(RepoRoot.Path(), "evals/baseline-golden.json"))
                .Count
        );
    }

    [Fact]
    public async Task Behavioral_grading_accepts_equivalent_content_instead_of_exact_answer_bytes()
    {
        var c = EvalCaseLoader.Load(Path.Combine(RepoRoot.Path(), "evals/golden/pagination"));
        var opts = Options.Create(new RoutingOptions());
        var router = new ModelRouter(new Triage(), new RuleBasedGuard(opts), opts);
        var result = await new EvalRunner(router, _ => new Alternative(c)).RunAsync(
            c,
            "golden-v1",
            default
        );
        Assert.True(result.Passed);
        Assert.Equal(100, result.Score);
    }
}
