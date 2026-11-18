using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Prompts;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Infrastructure.Routing;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Prompts;

/// <summary>Snapshots generated from fe2e2ec legacy renderers, before plan 024. Normalize random boundaries only.</summary>
public sealed class PromptCompatibilityTests
{
    private static void Snapshot(string name, string text)
    {
        var expected = File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "PromptSnapshots", name + ".txt")
            )
            .Replace("\r\n", "\n");
        var normalized = Regex.Replace(
            text.Replace("\r\n", "\n"),
            "(DATA|CONTEXT)-[0-9a-f]{32}",
            "$1-BOUNDARY"
        );
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("run-minimal", "implement", false)]
    [InlineData("run-full", "implement", true)]
    [InlineData("run-analyze", "analyze", false)]
    public void ExecutorV1MatchesLegacyPrompt(string name, string mode, bool full) =>
        Snapshot(
            name,
            RunPromptRenderer.Render(
                "PKG-1",
                "Title <value>",
                "Description & details",
                full ? "A plan" : null,
                mode,
                "ai/test",
                full ? "Failure" : null,
                full ? "src/a.cs:1\nclass A {}" : null
            )
        );

    private static WorkPackage Package() =>
        new(
            "PKG-1",
            "024",
            "Title <value>",
            "implementer",
            null,
            null,
            new[] { "PKG-0" },
            new[] { "src/**" },
            new[] { "README.md" },
            "ai/test",
            5,
            "Body & details"
        );

    [Theory]
    [InlineData("package-full", false)]
    [InlineData("package-fix", true)]
    public void PackageV1MatchesLegacyPrompt(string name, bool fix) =>
        Snapshot(
            name,
            PackagePromptRenderer.Render(
                new(Package(), "ai/test", "abc123", fix ? "Findings" : "Failure", fix)
            )
        );

    [Fact]
    public void ReadonlyPackageV1MatchesLegacyPrompt() =>
        Snapshot(
            "package-readonly",
            PackagePromptRenderer.Render(
                new(
                    Package() with
                    {
                        Role = "reviewer",
                        DependsOn = Array.Empty<string>(),
                        FilesScope = Array.Empty<string>(),
                        ReadScope = Array.Empty<string>(),
                    },
                    "ai/test",
                    "abc123"
                )
            )
        );

    [Fact]
    public async Task ReviewerV1MatchesLegacyPromptAndSendsItsProvenance()
    {
        using var temp = new TempDir();
        var runner = new ReviewerRunner();
        var decision = new RoutingDecision(
            ModelTier.T2,
            RoutingSource.Rule,
            "model",
            "claude",
            Array.Empty<string>(),
            null,
            5
        );
        var reviewer = new CliPackageReviewer(
            null!,
            runner,
            Options.Create(new DispatchOptions()),
            NullLogger<CliPackageReviewer>.Instance
        );
        await reviewer.ReviewAsync(
            new(
                Package(),
                new(temp.Path, "ai/test", "abc123", temp.Path),
                null!,
                decision,
                "abc123",
                2
            ),
            default
        );
        Snapshot("reviewer", runner.Last!.Prompt);
        Assert.Equal(
            ("reviewer/review", 1),
            (runner.Last.PromptTemplateId, runner.Last.PromptTemplateVersion)
        );
    }

    [Fact]
    public void TriageV1MatchesLegacyPrompt() =>
        Snapshot(
            "triage",
            LlmComplexityTriage.BuildPrompt(
                new("Title <value>", "Description & details", new[] { "src/**" })
            )
        );

    private sealed class ReviewerRunner : IAiCliRunner
    {
        public AiCliRequest? Last { get; private set; }

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Last = request;
            Directory.CreateDirectory(Path.Combine(request.WorkDir, ".ai-run"));
            File.WriteAllText(
                Path.Combine(request.WorkDir, ".ai-run", "review.json"),
                "{\"package_id\":\"PKG-1\",\"decision\":\"accept\",\"findings\":[]}"
            );
            return Task.FromResult(new AiCliResult(0, "", "", false, TimeSpan.Zero, false));
        }
    }
}
