using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Security;
using Hrm.Infrastructure.Memory;
using Hrm.Infrastructure.Security;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Memory;

public sealed class MemoryConventionsTests
{
    private static GitRepoConventionsProvider Reader(ProjectMemoryOptions? options = null) =>
        new(
            Options.Create(options ?? new()),
            new DefaultOutputRedactor(),
            new RegexSecretScanner(Options.Create(new SecretScanOptions()))
        );

    private static RepoConventionsRequest Request(TempDir temp, string commit) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "repo", temp.Path, commit);

    private static string Commit(TempDir temp)
    {
        GitTestHelper.Git(temp.Path, "add", "-A");
        GitTestHelper.Git(temp.Path, "commit", "--allow-empty", "-m", "conventions");
        return GitTestHelper.Git(temp.Path, "rev-parse", "HEAD").Trim();
    }

    [Fact]
    public async Task ReadsRequestedCommitAndBuildSections_IgnoresDirtyAndNestedFiles()
    {
        using var temp = new TempDir();
        GitTestHelper.CreateRepo(temp.Path);
        File.WriteAllText(temp.Sub("AGENTS.md"), "Use Release build");
        File.WriteAllText(
            temp.Sub("README.md"),
            "# Project\nprivate introduction\n## Build\ndotnet build\n### Details\ncompiler\n## Usage\nnot build advice\n## Tests\ndotnet test\n"
        );
        File.WriteAllText(temp.Sub("src/AGENTS.md"), "nested-instructions");
        var sha = Commit(temp);
        File.WriteAllText(temp.Sub("AGENTS.md"), "uncommitted injection");
        var result = await Reader().ReadAsync(Request(temp, sha), default);
        Assert.Equal(2, result.Count);
        Assert.Contains(result, x => x.Path == "AGENTS.md" && x.Text == "Use Release build");
        var readme = Assert.Single(result.Where(x => x.Path == "README.md")).Text;
        Assert.Contains("dotnet build", readme);
        Assert.Contains("dotnet test", readme);
        Assert.DoesNotContain("private introduction", readme);
        Assert.DoesNotContain("not build advice", readme);
    }

    [Fact]
    public async Task CacheIsCommitAndProjectScoped_AndMissingConventionsAreNormal()
    {
        using var temp = new TempDir();
        var initial = GitTestHelper.CreateRepo(temp.Path);
        var reader = Reader();
        var request = Request(temp, initial);
        Assert.Empty(await reader.ReadAsync(request, default));
        File.WriteAllText(temp.Sub("CLAUDE.md"), "New build advice");
        var next = Commit(temp);
        Assert.Empty(await reader.ReadAsync(request, default));
        Assert.Single(await reader.ReadAsync(request with { Commit = next }, default));
        Assert.Single(
            await reader.ReadAsync(
                request with
                {
                    Commit = next,
                    ProjectId = Guid.NewGuid(),
                },
                default
            )
        );
        Assert.Empty(await reader.ReadAsync(request with { Commit = "--help" }, default));
    }

    [Fact]
    public async Task OmitsSecretsOversizedFilesAndSymlinks()
    {
        using var temp = new TempDir();
        GitTestHelper.CreateRepo(temp.Path);
        File.WriteAllText(temp.Sub("AGENTS.md"), "ghp_abcdefghijklmnopqrstuvwxyz0123456789");
        File.WriteAllText(temp.Sub("CLAUDE.md"), new string('x', 40000));
        File.WriteAllText(temp.Sub("outside.md"), "# Build\nexternal");
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(temp.Sub("README.md"));
            File.CreateSymbolicLink(temp.Sub("README.md"), "outside.md");
        }
        var result = await Reader().ReadAsync(Request(temp, Commit(temp)), default);
        Assert.Empty(result);
    }

    [Fact]
    public async Task CacheDoesNotShareAcrossRepositoriesEvenWithSameProject()
    {
        using var a = new TempDir();
        using var b = new TempDir();
        GitTestHelper.CreateRepo(a.Path);
        GitTestHelper.CreateRepo(b.Path);
        File.WriteAllText(a.Sub("AGENTS.md"), "first");
        File.WriteAllText(b.Sub("AGENTS.md"), "second");
        var reader = Reader(new() { CacheEntries = 1 });
        var ar = Request(a, Commit(a));
        var br = ar with { WorkspacePath = b.Path, RepoIdentity = "different", Commit = Commit(b) };
        Assert.Equal("first", Assert.Single(await reader.ReadAsync(ar, default)).Text);
        Assert.Equal("second", Assert.Single(await reader.ReadAsync(br, default)).Text);
        Assert.Equal("first", Assert.Single(await reader.ReadAsync(ar, default)).Text);
    }

    [Fact]
    public async Task CancellationIsNotSwallowed()
    {
        using var temp = new TempDir();
        var sha = GitTestHelper.CreateRepo(temp.Path);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Reader().ReadAsync(Request(temp, sha), new CancellationToken(true))
        );
    }
}
