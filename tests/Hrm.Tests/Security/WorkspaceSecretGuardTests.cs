using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Dispatch;
using Hrm.Infrastructure.Security;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Security;

public sealed class WorkspaceSecretGuardTests
{
    [Fact]
    public async Task SystemCommitIsBlockedBeforeGitStagesASecret()
    {
        using var tmp = new TempDir();
        var path = tmp.Sub("repo");
        GitTestHelper.CreateRepo(path);
        var original = GitTestHelper.Git(path, "rev-parse", "HEAD").Trim();
        File.WriteAllText(Path.Combine(path, "leak.cs"), "AKIAABCDEFGHIJKLMNOP");
        var git = new GitWorkspaceGit(
            Options.Create(new WorkspaceOptions()),
            Options.Create(new DispatchOptions())
        );
        await Assert.ThrowsAsync<SecretDetectedException>(() =>
            git.CommitPendingAsync(path, "unsafe", default)
        );
        Assert.Equal(original, GitTestHelper.Git(path, "rev-parse", "HEAD").Trim());
        Assert.Empty(GitTestHelper.Git(path, "diff", "--cached"));
    }

    [Fact]
    public async Task ScansActualChangesAndIntermediateAgentCommitsEvenIfFinalDiffIsClean()
    {
        using var tmp = new TempDir();
        var path = tmp.Sub("repo");
        GitTestHelper.CreateRepo(path);
        var original = GitTestHelper.Git(path, "rev-parse", "HEAD").Trim();
        File.WriteAllText(Path.Combine(path, "leak.cs"), "AKIAABCDEFGHIJKLMNOP");
        var guard = new WorkspaceSecretGuard(
            new RegexSecretScanner(Options.Create(new SecretScanOptions())),
            Options.Create(new WorkspaceOptions()),
            Options.Create(new SecretScanOptions())
        );
        Assert.Contains(
            await guard.ScanAsync(path, original, default),
            f => f.RuleId == "aws-access-key"
        );
        GitTestHelper.Git(path, "add", "-A");
        GitTestHelper.Git(path, "commit", "-m", "agent commit");
        File.Delete(Path.Combine(path, "leak.cs"));
        GitTestHelper.Git(path, "add", "-A");
        GitTestHelper.Git(path, "commit", "-m", "remove secret");
        Assert.Empty(GitTestHelper.Git(path, "diff", original));
        Assert.Contains(
            await guard.ScanAsync(path, original, default),
            f => f.RuleId == "aws-access-key"
        );
    }
}
