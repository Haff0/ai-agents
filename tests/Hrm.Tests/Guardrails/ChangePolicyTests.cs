using Hrm.Application.Abstractions.Guardrails;
using Hrm.Infrastructure.Guardrails;

namespace Hrm.Tests.Guardrails;

public sealed class ChangePolicyTests
{
    private readonly ChangePolicyEvaluator _evaluator = new();

    private PolicyVerdict Evaluate(
        ChangedFile file,
        ChangePolicy? policy = null,
        ProjectChangePolicy? project = null,
        string[]? scope = null,
        long bytes = 100
    ) =>
        _evaluator.Evaluate(
            new(new[] { file }, bytes),
            policy ?? new(),
            scope ?? new[] { "src/**" },
            project
        );

    [Fact]
    public void OrdinaryChangeWithinScopeIsAllowed() =>
        Assert.Equal(PolicyDecision.Allowed, Evaluate(new("src/a.cs", 2, 1, 100)).Decision);

    [Theory]
    [InlineData(".github/workflows/ci.yml")]
    [InlineData("Dockerfile")]
    [InlineData("src/App/App.csproj")]
    [InlineData("src/Directory.Build.props")]
    [InlineData("scripts/install.sh")]
    [InlineData(".husky/pre-commit")]
    [InlineData("package-lock.json")]
    public void ProtectedChangesRequireReviewEvenWithBroadScope(string path)
    {
        var verdict = Evaluate(new(path, 1, 0, 100), scope: new[] { "**" });
        Assert.Equal(PolicyDecision.NeedsApproval, verdict.Decision);
        Assert.Contains(verdict.Violations, v => v.Rule == "ProtectedPath");
    }

    [Theory]
    [InlineData("../outside.cs")]
    [InlineData("/absolute.cs")]
    [InlineData("C:/outside.cs")]
    [InlineData("src/../outside.cs")]
    [InlineData("src\\a.cs")]
    [InlineData("src/a\u200b.cs")]
    [InlineData("src/a\n.cs")]
    public void NoncanonicalPathsCannotBeApproved(string path) =>
        Assert.Equal(PolicyDecision.Denied, Evaluate(new(path, 0, 0, 0)).Decision);

    [Fact]
    public void ScopeAndProtectionActionsCanBeTightenedButEmptyScopeRemainsReadOnly()
    {
        Assert.Equal(PolicyDecision.NeedsApproval, Evaluate(new("docs/a.md", 1, 0, 20)).Decision);
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(
                new("docs/a.md", 1, 0, 20),
                new() { OutOfScopeAction = PolicyAction.Denied }
            ).Decision
        );
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(new("src/a.cs", 1, 0, 20), scope: Array.Empty<string>()).Decision
        );
    }

    [Fact]
    public void HardLimitsIncludeDeletionsFileBytesAndDiffBytes()
    {
        Assert.Contains(
            Evaluate(new("src/a.cs", 1, 2, 20), new() { MaxLinesChanged = 2 }).Violations,
            v => v.Rule == "MaxLinesChanged"
        );
        Assert.Contains(
            Evaluate(new("src/a.cs", 1, 0, 1025), new() { MaxFileSizeKb = 1 }).Violations,
            v => v.Rule == "MaxFileSize"
        );
        Assert.Contains(
            Evaluate(
                new("src/a.cs", 1, 0, 20),
                new() { MaxDiffSizeKb = 1 },
                bytes: 1025
            ).Violations,
            v => v.Rule == "MaxDiffSize"
        );
        var many = _evaluator.Evaluate(
            new(new[] { new ChangedFile("src/a", 1, 0, 1), new("src/b", 1, 0, 1) }, 1),
            new() { MaxFilesChanged = 1 },
            new[] { "**" }
        );
        Assert.Contains(many.Violations, v => v.Rule == "MaxFilesChanged");
    }

    [Fact]
    public void ProjectSettingsIntersectAllowlistsAndClampToSystemLimits()
    {
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(
                new("src/a.cs", 4, 0, 10),
                new() { MaxLinesChanged = 3 },
                new() { MaxLinesChanged = 100 }
            ).Decision
        );
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(new("src/a.cs", 4, 0, 10), project: new() { MaxLinesChanged = 2 }).Decision
        );
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(
                new("src/a.cs", 1, 0, 10),
                new() { AllowedPaths = new() { "docs/**" } },
                new() { AllowedPaths = new() { "**" } }
            ).Decision
        );
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(
                new("src/a.cs", 1, 0, 10),
                project: new() { DeniedPaths = new() { "src/**" } }
            ).Decision
        );
    }

    [Fact]
    public void BinarySymlinkAndCommittedArtifactsAreDenied()
    {
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(new("src/a", 0, 0, 10, Binary: true)).Decision
        );
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(new("src/a", 0, 0, 10, Symlink: true)).Decision
        );
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(new(".ai-run/result.json", 1, 0, 10), scope: new[] { "**" }).Decision
        );
        Assert.Equal(
            PolicyDecision.Denied,
            Evaluate(new(".git/hooks/pre-commit", 1, 0, 10), scope: new[] { "**" }).Decision
        );
    }
}
