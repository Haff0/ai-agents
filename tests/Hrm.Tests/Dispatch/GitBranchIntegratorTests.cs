using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Dispatch;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Dispatch;

/// <summary>Hợp nhất nhánh package vào integration/&lt;plan&gt; trên repo Git thật (thư mục tạm), plan 003 phase 4.</summary>
public sealed class GitBranchIntegratorTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly string _root;
    private readonly string _repo;
    private readonly GitBranchIntegrator _sut;
    private readonly FakeVerifier _verifier = new();

    public GitBranchIntegratorTests()
    {
        _root = _tmp.Sub("ws");
        _repo = Path.Combine(_root, "repos", "demo");
        GitTestHelper.CreateRepo(_repo);
        _sut = new GitBranchIntegrator(
            Options.Create(new WorkspaceOptions { RootPath = _root }),
            Options.Create(new DispatchOptions()),
            _verifier,
            NullLogger<GitBranchIntegrator>.Instance
        );
    }

    public void Dispose()
    {
        // Gỡ worktree trước để xoá thư mục tạm không vướng khoá của git.
        try
        {
            _sut.ReleaseAsync("p1", _repo, default).GetAwaiter().GetResult();
        }
        catch { }
        _tmp.Dispose();
    }

    private void Branch(string name, string file, string content)
    {
        GitTestHelper.Git(_repo, "checkout", "-q", "-b", name, "main");
        File.WriteAllText(Path.Combine(_repo, file), content);
        GitTestHelper.Git(_repo, "add", "-A");
        GitTestHelper.Git(_repo, "commit", "-q", "-m", name);
        GitTestHelper.Git(_repo, "checkout", "-q", "main");
    }

    private string Tip(string branch) => GitTestHelper.Git(_repo, "rev-parse", branch).Trim();

    [Fact]
    public async Task Merge_DisjointBranches_AreBothIntegrated_AndBaseBranchIsUntouched()
    {
        Branch("ai/p1/a", "a.txt", "A\n");
        Branch("ai/p1/b", "b.txt", "B\n");
        var mainBefore = Tip("main");
        await _sut.PrepareAsync("p1", _repo, "main", default);

        var a = await _sut.MergeAsync(
            "p1",
            _repo,
            "main",
            new IntegrationBranch("A", "ai/p1/a"),
            default
        );
        var b = await _sut.MergeAsync(
            "p1",
            _repo,
            "main",
            new IntegrationBranch("B", "ai/p1/b"),
            default
        );

        Assert.True(a.Merged);
        Assert.True(b.Merged);
        Assert.Equal("integration/p1", a.IntegrationBranch);
        Assert.Equal(mainBefore, Tip("main"));
        var files = GitTestHelper.Git(_repo, "ls-tree", "-r", "--name-only", "integration/p1");
        Assert.Contains("a.txt", files);
        Assert.Contains("b.txt", files);
    }

    [Fact]
    public async Task Merge_ConflictingBranch_IsRejected_ListsFiles_AndLeavesIntegrationClean()
    {
        Branch("ai/p1/a", "shared.txt", "from A\n");
        Branch("ai/p1/b", "shared.txt", "from B\n");
        await _sut.PrepareAsync("p1", _repo, "main", default);
        Assert.True(
            (
                await _sut.MergeAsync(
                    "p1",
                    _repo,
                    "main",
                    new IntegrationBranch("A", "ai/p1/a"),
                    default
                )
            ).Merged
        );
        var tipAfterA = Tip("integration/p1");

        var b = await _sut.MergeAsync(
            "p1",
            _repo,
            "main",
            new IntegrationBranch("B", "ai/p1/b"),
            default
        );

        Assert.False(b.Merged);
        Assert.Contains("shared.txt", b.ConflictFiles);
        Assert.Equal(tipAfterA, Tip("integration/p1"));
        var next = Branch2("ai/p1/c", "c.txt", "C\n");
        Assert.True((await _sut.MergeAsync("p1", _repo, "main", next, default)).Merged);
    }

    private IntegrationBranch Branch2(string name, string file, string content)
    {
        Branch(name, file, content);
        return new IntegrationBranch("C", name);
    }

    [Fact]
    public async Task Merge_MissingBranch_ReportsNotMerged_WithoutThrowing()
    {
        await _sut.PrepareAsync("p1", _repo, "main", default);

        var result = await _sut.MergeAsync(
            "p1",
            _repo,
            "main",
            new IntegrationBranch("X", "ai/p1/nope"),
            default
        );

        Assert.False(result.Merged);
        Assert.Empty(result.ConflictFiles);
        Assert.Contains("không tồn tại", result.Detail);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("ai/../main")]
    [InlineData("-x")]
    [InlineData("ai/x.lock")]
    public async Task Merge_InvalidPackageBranchName_Throws(string name)
    {
        await _sut.PrepareAsync("p1", _repo, "main", default);

        await Assert.ThrowsAsync<WorkspaceException>(() =>
            _sut.MergeAsync("p1", _repo, "main", new IntegrationBranch("X", name), default)
        );
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("a b")]
    [InlineData("")]
    public async Task Prepare_InvalidPlanId_Throws(string plan)
    {
        await Assert.ThrowsAsync<WorkspaceException>(() =>
            _sut.PrepareAsync(plan, _repo, "main", default)
        );
    }

    [Fact]
    public async Task Prepare_RepoOutsideWorkspace_Throws()
    {
        var outside = _tmp.Sub("elsewhere");
        GitTestHelper.CreateRepo(outside);

        await Assert.ThrowsAsync<WorkspaceException>(() =>
            _sut.PrepareAsync("p1", outside, "main", default)
        );
    }

    [Fact]
    public async Task Prepare_Twice_KeepsPreviousIntegrationBranchAsBackup()
    {
        Branch("ai/p1/a", "a.txt", "A\n");
        await _sut.PrepareAsync("p1", _repo, "main", default);
        await _sut.MergeAsync("p1", _repo, "main", new IntegrationBranch("A", "ai/p1/a"), default);
        var oldTip = Tip("integration/p1");

        await _sut.PrepareAsync("p1", _repo, "main", default);

        Assert.Equal(Tip("main"), Tip("integration/p1"));
        var branches = GitTestHelper.Git(_repo, "branch", "--list", "integration/p1-prev-*");
        Assert.Contains("integration/p1-prev-", branches);
        var backup = branches.Trim().TrimStart('*').Trim();
        Assert.Equal(oldTip, Tip(backup));
    }

    [Fact]
    public async Task Verify_WithoutWorktree_FailsWithExplanation_AndDoesNotRunCommands()
    {
        var result = await _sut.VerifyAsync("p1", _repo, default);

        Assert.False(result.Passed);
        Assert.Equal(0, _verifier.Calls);
    }

    [Fact]
    public async Task Verify_RunsConfiguredCommandsInIntegrationWorktree()
    {
        Branch("ai/p1/a", "a.txt", "A\n");
        await _sut.PrepareAsync("p1", _repo, "main", default);
        await _sut.MergeAsync("p1", _repo, "main", new IntegrationBranch("A", "ai/p1/a"), default);

        var result = await _sut.VerifyAsync("p1", _repo, default);

        Assert.True(result.Passed);
        Assert.Equal(1, _verifier.Calls);
        Assert.Contains(
            "a.txt",
            Directory.EnumerateFiles(_verifier.LastWorkDir!).Select(Path.GetFileName)
        );
        Assert.Contains("dotnet build", _verifier.LastCommands!);
    }

    [Fact]
    public async Task Release_IsIdempotent_AndKeepsTheBranch()
    {
        Branch("ai/p1/a", "a.txt", "A\n");
        await _sut.PrepareAsync("p1", _repo, "main", default);
        await _sut.MergeAsync("p1", _repo, "main", new IntegrationBranch("A", "ai/p1/a"), default);

        await _sut.ReleaseAsync("p1", _repo, default);
        await _sut.ReleaseAsync("p1", _repo, default);

        Assert.NotEmpty(GitTestHelper.Git(_repo, "branch", "--list", "integration/p1").Trim());
    }

    private sealed class FakeVerifier : IIntegrationVerifier
    {
        public int Calls { get; private set; }
        public string? LastWorkDir { get; private set; }
        public IReadOnlyList<string>? LastCommands { get; private set; }

        public Task<IntegrationVerification> VerifyAsync(
            string workDir,
            IReadOnlyList<string> commandLines,
            TimeSpan timeout,
            CancellationToken ct
        )
        {
            Calls++;
            LastWorkDir = workDir;
            LastCommands = commandLines;
            return Task.FromResult(new IntegrationVerification(true, null));
        }
    }
}
