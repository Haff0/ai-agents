using System.Text.Json;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Evals;
using Hrm.Infrastructure.Routing;
using Hrm.Tests.Routing;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Prompts;

public sealed class EvalPromptVersionTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1,1")]
    [InlineData("1,2,3")]
    [InlineData("v1")]
    [InlineData("1,")]
    [InlineData("2147483648")]
    public void InvalidVersionArgumentsAreRejected(string value)
    {
        var args = new[] { "--fake-compare", "--prompt-version", value };
        Assert.Throws<FormatException>(() => EvalPromptSelection.Extract(ref args));
    }

    [Fact]
    public void SelectionRemovesOnlyItsOwnArgumentsAndRequiresValue()
    {
        var args = new[] { "--fake", "--prompt-version", "1,2", "--cases", "cases" };
        var selected = EvalPromptSelection.Extract(ref args);
        Assert.Equal(new[] { 1, 2 }, selected.Versions);
        Assert.Equal(new[] { "--fake", "--cases", "cases" }, args);
        args = new[] { "--prompt-version" };
        Assert.Throws<FormatException>(() => EvalPromptSelection.Extract(ref args));
    }

    [Fact]
    public async Task TwoVersionsRenderDifferentActualPromptsAndReportMatchingMetadata()
    {
        using var files = new PromptTestDirectory();
        files.AddVersion(2);
        var options = Options.Create(new RoutingOptions());
        var router = new ModelRouter(new OfflineTriage(), new RuleBasedGuard(options), options);
        var cases = EvalCaseLoader
            .LoadAll(Path.Combine(RepoRoot.Path(), "evals", "cases"))
            .Take(1)
            .ToArray();
        var observed = new List<AiCliRequest>();
        var variants = new[] { 1, 2 }
            .Select(v => new EvalVariant(
                $"v{v}",
                $"executor/run.v{v}",
                router,
                c => new CaptureRunner(c, observed)
            )
            {
                Prompts = files.Prompts(v),
            })
            .ToArray();
        var samples = await EvalComparison.RunAsync(cases, variants, 1, default);
        Assert.Equal(2, samples.Count);
        Assert.All(samples, s => Assert.True(s.Result.Passed));
        Assert.DoesNotContain("VERSION-TWO", observed[0].Prompt);
        Assert.Contains("VERSION-TWO", observed[1].Prompt);
        Assert.Equal(new int?[] { 1, 2 }, samples.Select(s => s.Result.PromptTemplateVersion));
        Assert.Equal(new int?[] { 1, 2 }, observed.Select(r => r.PromptTemplateVersion));
        Assert.All(observed, r => Assert.Equal("executor/run", r.PromptTemplateId));
        using var output = new TempDir();
        EvalComparison.Write(output.Path, samples);
        Assert.Contains("executor/run.v2", File.ReadAllText(output.Sub("comparison.csv")));
        Assert.Contains("executor/run.v1", File.ReadAllText(output.Sub("comparison.md")));
    }

    [Fact]
    public async Task CliComparisonLoadsBothVersionsAndKeepsSyntheticLabel()
    {
        using var files = new PromptTestDirectory();
        files.AddVersion(2);
        using var temp = new TempDir();
        var testCase = EvalCaseLoader.LoadAll(Path.Combine(RepoRoot.Path(), "evals", "cases"))[0];
        var caseRoot = temp.Sub("cases");
        var target = Path.Combine(caseRoot, testCase.Id);
        foreach (
            var file in Directory.GetFiles(testCase.DirectoryPath, "*", SearchOption.AllDirectories)
        )
        {
            var destination = Path.Combine(
                target,
                Path.GetRelativePath(testCase.DirectoryPath, file)
            );
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        var output = temp.Sub("output");
        var code = await Hrm.Evals.Program.Main(
            new[]
            {
                "--fake-compare",
                "--cases",
                caseRoot,
                "--output",
                output,
                "--repeat",
                "1",
                "--prompt-version",
                "1,2",
                "--prompts",
                files.Path,
            }
        );
        Assert.Equal(0, code);
        using var report = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(output, "comparison.json"))
        );
        Assert.True(report.RootElement.GetProperty("IsFixture").GetBoolean());
        var samples = report.RootElement.GetProperty("Samples").EnumerateArray().ToArray();
        Assert.Equal(4, samples.Length);
        Assert.Equal(
            2,
            samples.Count(s => s.GetProperty("Result").GetProperty("Passed").GetBoolean())
        );
        Assert.Equal(
            new[] { 1, 2 },
            samples
                .Select(s =>
                    s.GetProperty("Result").GetProperty("PromptTemplateVersion").GetInt32()
                )
                .Distinct()
                .Order()
        );
    }

    private sealed class OfflineTriage : IComplexityTriage
    {
        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult<TriageResult?>(null);
    }

    private sealed class CaptureRunner(EvalCase testCase, List<AiCliRequest> observed)
        : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            observed.Add(request);
            return new GoldenFixtureRunner(testCase).RunAsync(request, ct);
        }
    }
}
