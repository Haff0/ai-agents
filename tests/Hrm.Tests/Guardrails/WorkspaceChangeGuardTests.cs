using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Dispatch;
using Hrm.Infrastructure.Guardrails;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Guardrails;

public sealed class WorkspaceChangeGuardTests
{
    private static WorkspaceChangeGuard Guard(ChangePolicy? policy = null) =>
        new(
            new ChangePolicyEvaluator(),
            Options.Create(policy ?? new()),
            Options.Create(new WorkspaceOptions())
        );

    [Fact]
    public async Task DirectSystemCommitCannotBypassProtectionByUsingAnUnrestrictedScope()
    {
        using var tmp = new TempDir();
        var path = tmp.Sub("repo");
        var baseline = GitTestHelper.CreateRepo(path);
        Directory.CreateDirectory(Path.Combine(path, ".github"));
        File.WriteAllText(Path.Combine(path, ".github/ci.yml"), "name: sensitive\n");
        var git = new GitWorkspaceGit(
            Options.Create(new WorkspaceOptions()),
            Options.Create(new DispatchOptions())
        );
        await Assert.ThrowsAsync<ChangePolicyException>(() =>
            git.CommitPendingAsync(path, "bypass", default)
        );
        Assert.Equal(baseline, GitTestHelper.Git(path, "rev-parse", "HEAD").Trim());
        Assert.Empty(GitTestHelper.Git(path, "diff", "--cached"));
    }

    [Fact]
    public async Task HostPatchIncludesUntrackedChangesAndIgnoresAgentClaimsWithoutChangingIndex()
    {
        using var tmp = new TempDir();
        var path = tmp.Sub("repo");
        var baseline = GitTestHelper.CreateRepo(path);
        File.WriteAllText(Path.Combine(path, "src/b.cs"), "class B {}\n");
        Directory.CreateDirectory(Path.Combine(path, ".ai-run"));
        File.WriteAllText(Path.Combine(path, ".ai-run/changes.patch"), "agent claimed no change");
        var report = await Guard().EvaluateAsync(path, baseline, new[] { "src/**" }, null, default);
        Assert.Equal(PolicyDecision.Allowed, report.Verdict.Decision);
        Assert.Contains("class B {}", report.Patch);
        Assert.DoesNotContain("agent claimed", report.Patch);
        Assert.Empty(GitTestHelper.Git(path, "diff", "--cached"));
        var copy = tmp.Sub("copy");
        GitTestHelper.Git(tmp.Path, "clone", path, copy);
        var patch = tmp.Sub("actual.patch");
        File.WriteAllText(patch, report.Patch);
        GitTestHelper.Git(copy, "apply", "--check", patch);
    }

    [Fact]
    public async Task UntrackedLinesThatLookLikeDiffHeadersStillCountTowardsLimits()
    {
        using var tmp = new TempDir();
        var path = tmp.Sub("repo");
        var baseline = GitTestHelper.CreateRepo(path);
        File.WriteAllText(Path.Combine(path, "src/b.txt"), "++ fake header\n++ second header\n");
        var report = await Guard(new() { MaxLinesChanged = 1 })
            .EvaluateAsync(path, baseline, new[] { "**" }, null, default);
        Assert.Contains(report.Verdict.Violations, v => v.Rule == "MaxLinesChanged");
    }

    [Fact]
    public async Task DeniedChangesCanBeRestoredToBaseWithoutCommitting()
    {
        using var tmp = new TempDir();
        var path = tmp.Sub("repo");
        var baseline = GitTestHelper.CreateRepo(path);
        File.WriteAllText(Path.Combine(path, "src/a.cs"), new string('a', 2048));
        File.WriteAllText(Path.Combine(path, "new.txt"), "untracked");
        var guard = Guard(new() { MaxFileSizeKb = 1 });
        Assert.Equal(
            PolicyDecision.Denied,
            (await guard.EvaluateAsync(path, baseline, new[] { "**" }, null, default))
                .Verdict
                .Decision
        );
        await guard.RestoreAsync(path, baseline, default);
        Assert.Equal("class A {}\n", File.ReadAllText(Path.Combine(path, "src/a.cs")));
        Assert.False(File.Exists(Path.Combine(path, "new.txt")));
        Assert.Equal(baseline, GitTestHelper.Git(path, "rev-parse", "HEAD").Trim());
    }

    [Fact]
    public async Task ArtifactsCommittedByAnAgentCannotEnterAnAcceptedBranch()
    {
        using var tmp = new TempDir();
        var path = tmp.Sub("repo");
        var baseline = GitTestHelper.CreateRepo(path);
        Directory.CreateDirectory(Path.Combine(path, ".ai-run"));
        File.WriteAllText(Path.Combine(path, ".ai-run/result.json"), "{}");
        GitTestHelper.Git(path, "add", "-A");
        GitTestHelper.Git(path, "commit", "-m", "bad artifacts");
        var report = await Guard().EvaluateAsync(path, baseline, new[] { "**" }, null, default);
        Assert.Contains(report.Verdict.Violations, v => v.Rule == "CommittedArtifact");
    }

    [Fact]
    public async Task ArtifactSymlinksAreDeniedBeforeHostReadsThem()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var tmp = new TempDir();
        var path = tmp.Sub("repo");
        var baseline = GitTestHelper.CreateRepo(path);
        Directory.CreateDirectory(Path.Combine(path, ".ai-run"));
        File.WriteAllText(tmp.Sub("outside"), "private");
        File.CreateSymbolicLink(Path.Combine(path, ".ai-run/result.json"), tmp.Sub("outside"));
        var report = await Guard().EvaluateAsync(path, baseline, new[] { "**" }, null, default);
        Assert.Equal(PolicyDecision.Denied, report.Verdict.Decision);
        Assert.DoesNotContain("private", System.Text.Json.JsonSerializer.Serialize(report));
    }
}
