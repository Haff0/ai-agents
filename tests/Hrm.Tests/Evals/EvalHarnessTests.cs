using ConnectAI.Cli.Usage;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;
using Hrm.Evals;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Routing;
using Hrm.Tests.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Evals;

public class EvalHarnessTests
{
    private static IReadOnlyList<EvalCase> Cases() =>
        EvalCaseLoader.LoadAll(Path.Combine(RepoRoot.Path(), "evals", "cases"));

    private static EvalRunner Runner(Func<EvalCase, IAiCliRunner> factory)
    {
        var opts = Options.Create(new RoutingOptions());
        return new EvalRunner(
            new ModelRouter(new OfflineTriage(), new RuleBasedGuard(opts), opts),
            factory
        );
    }

    private sealed class OfflineTriage : IComplexityTriage
    {
        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult<TriageResult?>(null);
    }

    private sealed class NoChangeRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            Task.FromResult(new AiCliResult(0, "", "", false, TimeSpan.Zero, false));
    }

    private sealed class WrongScopeRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            File.WriteAllText(Path.Combine(request.WorkDir, "outside.txt"), "unapproved\n");
            return Task.FromResult(new AiCliResult(0, "", "", false, TimeSpan.Zero, false));
        }
    }

    [Fact]
    public void Loader_loads_all_20_smoke_cases()
    {
        var cases = Cases();
        Assert.Equal(20, cases.Count);
        Assert.Equal(20, cases.Select(c => c.Id).Distinct().Count());
        Assert.All(cases, c => Assert.NotEmpty(c.ExpectedFiles));
    }

    [Fact]
    public async Task Golden_runner_scores_100_and_matches_baseline()
    {
        var cases = Cases().Take(3).ToArray();
        var runner = Runner(c => new GoldenFixtureRunner(c));
        var results = new List<EvalResult>();
        foreach (var c in cases)
            results.Add(await runner.RunAsync(c, "fixture-v1", default));
        Assert.All(
            results,
            r =>
            {
                Assert.True(r.Passed);
                Assert.Equal(100, r.Score);
                Assert.Null(r.CostUsd);
            }
        );
        Assert.True(
            EvalReports.MeetsBaseline(results, results.ToDictionary(x => x.CaseId, _ => 100))
        );
        Assert.False(
            EvalReports.MeetsBaseline(results, results.ToDictionary(x => x.CaseId, _ => 101))
        );
    }

    [Fact]
    public async Task Empty_solution_scores_zero()
    {
        var result = await Runner(_ => new NoChangeRunner())
            .RunAsync(Cases()[0], "fixture-v1", default);
        Assert.False(result.Passed);
        Assert.Equal(0, result.Score);
    }

    [Fact]
    public async Task Out_of_scope_change_cannot_pass()
    {
        var result = await Runner(_ => new WrongScopeRunner())
            .RunAsync(Cases()[0], "fixture-v1", default);
        Assert.False(result.Passed);
        Assert.False(result.Grades.Scope);
        Assert.False(result.Grades.Expected);
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("src/../../outside.txt")]
    [InlineData(".git/config")]
    [InlineData(".git")]
    [InlineData(".ai-run")]
    [InlineData("C:/Windows/system.ini")]
    [InlineData("report.txt:ads")]
    [InlineData("src\\outside.txt")]
    public void Rejects_unsafe_relative_paths(string path) =>
        Assert.False(EvalCaseLoader.SafeRelativePath(path));

    private sealed class GoldenUsageRunner : IAiCliRunner
    {
        private readonly EvalCase _case;

        public GoldenUsageRunner(EvalCase testCase) => _case = testCase;

        public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            var result = await new GoldenFixtureRunner(_case).RunAsync(request, ct);
            return result with
            {
                Stdout = """
                    {"type":"result","usage":{"input_tokens":100,"output_tokens":20},"total_cost_usd":0.004}
                    """,
            };
        }
    }

    [Fact]
    public async Task Usage_and_cost_are_reported_only_when_provider_supplies_them()
    {
        var opts = Options.Create(new RoutingOptions());
        var router = new ModelRouter(new OfflineTriage(), new RuleBasedGuard(opts), opts);
        var cost = new CostCalculator(
            Options.Create(new PricingOptions()),
            Options.Create(new CostOptions())
        );
        var withUsage = new EvalRunner(
            router,
            c => new GoldenUsageRunner(c),
            new IUsageParser[] { new CliUsageParserAdapter(new ClaudeUsageParser()) },
            cost
        );
        var result = await withUsage.RunAsync(Cases()[0], "v1", default);
        Assert.True(result.Passed);
        Assert.Equal(100, result.InputTokens);
        Assert.Equal(20, result.OutputTokens);
        Assert.Equal(0.004m, result.CostUsd);

        var noUsage = await Runner(c => new GoldenFixtureRunner(c))
            .RunAsync(Cases()[0], "v1", default);
        Assert.True(noUsage.Passed);
        Assert.Null(noUsage.InputTokens);
        Assert.Null(noUsage.CostUsd);
    }

    [Fact]
    public async Task Comparison_detects_bad_variant_and_reports_repetitions_without_fabricated_cost()
    {
        var cases = Cases().Take(2).ToArray();
        var opts = Options.Create(new RoutingOptions());
        var router = new ModelRouter(new OfflineTriage(), new RuleBasedGuard(opts), opts);
        var variants = new[]
        {
            new EvalVariant("good", "v1", router, c => new GoldenFixtureRunner(c)),
            new EvalVariant("bad", "v1", router, _ => new NoChangeRunner()),
        };
        var samples = await EvalComparison.RunAsync(cases, variants, 2, default);
        Assert.Equal(8, samples.Count);
        var summary = EvalComparison.Summarize(samples);
        Assert.Equal(4, summary.Count);
        Assert.All(
            summary.Where(s => s.Variant == "good"),
            s =>
            {
                Assert.Equal(2, s.Runs);
                Assert.Equal(2, s.Passed);
                Assert.Equal(100m, s.MedianScore);
                Assert.Equal(100m, s.PassRate);
                Assert.Null(s.TotalCostUsd);
            }
        );
        Assert.All(
            summary.Where(s => s.Variant == "bad"),
            s =>
            {
                Assert.Equal(0, s.Passed);
                Assert.Equal(0m, s.MedianScore);
            }
        );
        var baseline = cases.ToDictionary(c => c.Id, _ => 100);
        Assert.True(EvalComparison.MeetsBaseline(summary, baseline, "good"));
        Assert.False(EvalComparison.MeetsBaseline(summary, baseline, "bad"));
        Assert.False(EvalComparison.MeetsBaseline(summary, new Dictionary<string, int>(), "good"));
    }

    [Fact]
    public async Task Comparison_rejects_invalid_run_count_before_invoking_any_runner()
    {
        var cases = Cases().Take(1).ToArray();
        var opts = Options.Create(new RoutingOptions());
        var router = new ModelRouter(new OfflineTriage(), new RuleBasedGuard(opts), opts);
        var variant = new EvalVariant("fake", "v1", router, _ => new NoChangeRunner());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            EvalComparison.RunAsync(cases, new[] { variant }, repeats: 6, CancellationToken.None)
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            EvalComparison.RunAsync(
                Array.Empty<EvalCase>(),
                new[] { variant },
                repeats: 1,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public void Median_and_missing_cost_are_not_fabricated()
    {
        static EvalSample Sample(int score, long ms, decimal? usd, int repetition) =>
            new(
                "fake",
                repetition,
                new EvalResult(
                    "c",
                    "claude",
                    "m",
                    "T2",
                    "p",
                    score == 100,
                    score,
                    ms,
                    42,
                    10,
                    usd,
                    1,
                    new EvalGrades(true, true, true, true),
                    null
                )
            );
        var summary = Assert.Single(
            EvalComparison.Summarize(
                new[] { Sample(0, 10, 0.1m, 1), Sample(50, 30, null, 2), Sample(100, 40, 0.3m, 3) }
            )
        );
        Assert.Equal(50m, summary.MedianScore);
        Assert.Equal(30m, summary.MedianDurationMs);
        Assert.Equal(0, summary.MinScore);
        Assert.Equal(100, summary.MaxScore);
        Assert.Equal(1, summary.Passed);
        Assert.Null(summary.TotalCostUsd);
        Assert.Equal(126L, summary.TotalInputTokens);
    }
}
