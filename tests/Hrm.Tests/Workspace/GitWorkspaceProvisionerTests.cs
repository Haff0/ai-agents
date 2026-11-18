using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Workspace;

public class GitWorkspaceProvisionerTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly string _origin;
    private readonly string _baseCommit;
    private readonly GitWorkspaceProvisioner _sut;
    private readonly WorkspaceOptions _options;

    public GitWorkspaceProvisionerTests()
    {
        _origin = _tmp.Sub("origin");
        _baseCommit = GitTestHelper.CreateRepo(_origin);
        _options = new WorkspaceOptions { RootPath = _tmp.Sub("root"), AllowFileRepos = true };
        _sut = new GitWorkspaceProvisioner(Options.Create(_options));
    }

    private readonly List<Hrm.Application.Abstractions.Workspace.Workspace> _live = new();

    private async Task<Hrm.Application.Abstractions.Workspace.Workspace> ProvisionAsync(
        WorkspaceRequest request,
        CancellationToken ct
    )
    {
        var work = await _sut.ProvisionAsync(request, ct);
        _live.Add(work);
        return work;
    }

    public void Dispose()
    {
        foreach (var work in _live.AsEnumerable().Reverse())
            _sut.CleanupAsync(work, default).GetAwaiter().GetResult();
        _tmp.Dispose();
    }

    private WorkspaceRequest Request(
        string? url = null,
        string branch = "ai/plan/pkg-1",
        Guid? id = null
    ) => new(id ?? Guid.NewGuid(), url ?? GitTestHelper.FileUrl(_origin), "main", branch);

    [Fact]
    public async Task Provision_CreatesWorktreeOnBranchAtBaseCommit()
    {
        var ws = await ProvisionAsync(Request(), CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(ws.Path, "src", "a.cs")));
        Assert.Equal(_baseCommit, ws.BaseCommit);
        Assert.Equal("ai/plan/pkg-1", ws.BranchName);
        Assert.Equal(
            "ai/plan/pkg-1",
            GitTestHelper.Git(ws.Path, "rev-parse", "--abbrev-ref", "HEAD").Trim()
        );
        Assert.StartsWith(Path.GetFullPath(_options.RootPath), ws.Path);
    }

    [Fact]
    public async Task Provision_ExcludesAiRunDirectory()
    {
        var ws = await ProvisionAsync(Request(), CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(ws.Path, ".ai-run"));
        File.WriteAllText(Path.Combine(ws.Path, ".ai-run", "result.json"), "{}");

        var status = GitTestHelper.Git(ws.Path, "status", "--porcelain");
        Assert.DoesNotContain(".ai-run", status);
    }

    [Fact]
    public async Task Provision_ReusesCachedRepoForSecondRun()
    {
        var a = await ProvisionAsync(Request(branch: "ai/p/one"), CancellationToken.None);
        var b = await ProvisionAsync(Request(branch: "ai/p/two"), CancellationToken.None);

        Assert.Equal(a.RepoPath, b.RepoPath);
        Assert.NotEqual(a.Path, b.Path);
    }

    [Fact]
    public async Task Provision_AfterWorkerDiedMidRun_RecreatesStaleRunDirectoryAndBranch()
    {
        // Worker chết giữa run (kill -9): thư mục run và nhánh còn sót; request được thu hồi và chạy lại cùng id/nhánh.
        var id = Guid.NewGuid();
        var first = await ProvisionAsync(
            Request(branch: "ai/p/dead", id: id),
            CancellationToken.None
        );
        File.WriteAllText(Path.Combine(first.Path, "half-done.txt"), "dở dang");
        await first.Lifetime!.DisposeAsync(); // a terminated process releases the OS usage handle

        var second = await ProvisionAsync(
            Request(branch: "ai/p/dead", id: id),
            CancellationToken.None
        );

        Assert.Equal(first.Path, second.Path);
        Assert.False(File.Exists(Path.Combine(second.Path, "half-done.txt")));
        Assert.Equal(_baseCommit, second.BaseCommit);
        Assert.Equal(
            "ai/p/dead",
            GitTestHelper.Git(second.Path, "rev-parse", "--abbrev-ref", "HEAD").Trim()
        );
    }

    [Fact]
    public async Task Provision_WaitsForCrossProcessRepoLock()
    {
        var first = await ProvisionAsync(Request(branch: "ai/p/one"), CancellationToken.None);
        var lockFile = Directory
            .GetFiles(Path.Combine(_options.RootPath, "repos"), "*.lock")
            .Single();

        // Một process khác (Worker khác dùng chung volume) đang giữ khoá repo.
        var other = new FileStream(
            lockFile,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None
        );
        Task<Hrm.Application.Abstractions.Workspace.Workspace> pending;
        try
        {
            pending = ProvisionAsync(Request(branch: "ai/p/two"), CancellationToken.None);
            await Task.Delay(500);
            Assert.False(pending.IsCompleted, "Phải chờ khoá của process khác.");
        }
        finally
        {
            other.Dispose();
        }

        var second = await pending.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.NotEqual(first.Path, second.Path);
    }

    [Fact]
    public async Task Cleanup_RemovesWorktreeAndIsIdempotent()
    {
        var ws = await ProvisionAsync(Request(), CancellationToken.None);

        await _sut.CleanupAsync(ws, CancellationToken.None);
        Assert.False(Directory.Exists(ws.Path));
        Assert.DoesNotContain("runs", GitTestHelper.Git(ws.RepoPath, "worktree", "list"));

        await _sut.CleanupAsync(ws, CancellationToken.None);
        Assert.False(Directory.Exists(ws.Path));
    }

    [Fact]
    public async Task Cleanup_RemovesDirtyWorktree()
    {
        var ws = await ProvisionAsync(Request(), CancellationToken.None);
        File.WriteAllText(Path.Combine(ws.Path, "src", "a.cs"), "dirty");
        File.WriteAllText(Path.Combine(ws.Path, "untracked.txt"), "x");

        await _sut.CleanupAsync(ws, CancellationToken.None);
        Assert.False(Directory.Exists(ws.Path));
    }

    [Theory]
    [InlineData("feature/x")]
    [InlineData("ai/../evil")]
    [InlineData("ai/a b")]
    [InlineData("ai/x;rm")]
    [InlineData("ai/")]
    [InlineData("")]
    public async Task Provision_RejectsBadBranchName(string branch)
    {
        await Assert.ThrowsAsync<WorkspaceException>(() =>
            ProvisionAsync(Request(branch: branch), CancellationToken.None)
        );
    }

    [Fact]
    public async Task Provision_RejectsNullOrEmptyRepoUrl()
    {
        var ex = await Assert.ThrowsAsync<WorkspaceException>(() =>
            ProvisionAsync(
                new WorkspaceRequest(Guid.NewGuid(), null, "main", "ai/x"),
                CancellationToken.None
            )
        );
        Assert.Contains("RepoUrl", ex.Message);
    }

    [Theory]
    [InlineData("http://example.com/a.git")]
    [InlineData("ftp://example.com/a.git")]
    [InlineData("--upload-pack=evil")]
    [InlineData("not a url")]
    public async Task Provision_RejectsDisallowedRepoUrl(string url)
    {
        await Assert.ThrowsAsync<WorkspaceException>(() =>
            ProvisionAsync(Request(url), CancellationToken.None)
        );
    }

    [Fact]
    public async Task Provision_RejectsFileRepoWhenNotAllowed()
    {
        var strict = new GitWorkspaceProvisioner(
            Options.Create(new WorkspaceOptions { RootPath = _tmp.Sub("root2") })
        );
        await Assert.ThrowsAsync<WorkspaceException>(() =>
            strict.ProvisionAsync(Request(), CancellationToken.None)
        );
    }

    [Fact]
    public async Task Provision_RejectsBadBaseBranch()
    {
        var req = Request() with { BaseBranch = "../x" };
        await Assert.ThrowsAsync<WorkspaceException>(() =>
            ProvisionAsync(req, CancellationToken.None)
        );
    }

    [Fact]
    public async Task Cleanup_RejectsPathOutsideRoot()
    {
        var outside = _tmp.Sub("outside");
        Directory.CreateDirectory(outside);
        var ws = new Hrm.Application.Abstractions.Workspace.Workspace(
            outside,
            "ai/x",
            "abc",
            _origin
        );

        await Assert.ThrowsAsync<WorkspaceException>(() =>
            _sut.CleanupAsync(ws, CancellationToken.None)
        );
        Assert.True(Directory.Exists(outside));

        var traversal = new Hrm.Application.Abstractions.Workspace.Workspace(
            Path.Combine(_options.RootPath, "runs", "..", "..", "outside"),
            "ai/x",
            "abc",
            _origin
        );
        await Assert.ThrowsAsync<WorkspaceException>(() =>
            _sut.CleanupAsync(traversal, CancellationToken.None)
        );
        Assert.True(Directory.Exists(outside));
    }
}
