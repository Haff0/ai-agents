using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Infrastructure.Workspace;
using Hrm.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Workspace;

public class WorkspaceSweeperTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly WorkspaceOptions _options;
    private readonly WorkspaceSweeper _sweeper;

    public WorkspaceSweeperTests()
    {
        _options = new WorkspaceOptions
        {
            RootPath = _tmp.Sub("root"),
            RetentionHours = 24,
            AllowFileRepos = true,
        };
        _sweeper = new WorkspaceSweeper(
            Options.Create(_options),
            NullLogger<WorkspaceSweeper>.Instance
        );
    }

    public void Dispose() => _tmp.Dispose();

    private string RunDir(Guid id) => Path.Combine(_tmp.Sub("root"), "runs", id.ToString("N"));

    /// <summary>Tạo thư mục run có vài file, rồi đặt mốc ghi (thư mục + mục con) cách đây <paramref name="age"/>.</summary>
    private string MakeRun(Guid id, TimeSpan age)
    {
        var dir = RunDir(id);
        Directory.CreateDirectory(Path.Combine(dir, ".ai-run"));
        File.WriteAllText(Path.Combine(dir, "a.txt"), "x");
        File.WriteAllText(Path.Combine(dir, ".ai-run", "result.json"), "{}");
        Age(dir, age);
        return dir;
    }

    private static void Age(string dir, TimeSpan age)
    {
        var when = DateTime.UtcNow - age;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(f, when);
        foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories))
            Directory.SetLastWriteTimeUtc(d, when);
        Directory.SetLastWriteTimeUtc(dir, when);
    }

    private static Func<Guid, CancellationToken, Task<bool>> Never =>
        (_, _) => Task.FromResult(false);

    [Fact]
    public async Task Sweep_RemovesExpired_KeepsFreshAndActive()
    {
        var expired = Guid.NewGuid();
        var fresh = Guid.NewGuid();
        var active = Guid.NewGuid();
        MakeRun(expired, TimeSpan.FromHours(48));
        MakeRun(fresh, TimeSpan.FromHours(1));
        MakeRun(active, TimeSpan.FromHours(48));

        var result = await _sweeper.SweepAsync(
            (id, _) => Task.FromResult(id == active),
            CancellationToken.None
        );

        Assert.False(Directory.Exists(RunDir(expired)));
        Assert.True(Directory.Exists(RunDir(fresh)));
        Assert.True(Directory.Exists(RunDir(active)));
        Assert.Equal(
            new WorkspaceSweepResult(
                Scanned: 3,
                Removed: 1,
                SkippedFresh: 1,
                SkippedActive: 1,
                Failed: 0
            ),
            result
        );
    }

    [Fact]
    public async Task Sweep_FileRecentlyWrittenInsideOldRun_KeepsIt()
    {
        var id = Guid.NewGuid();
        var dir = MakeRun(id, TimeSpan.FromHours(48));
        File.SetLastWriteTimeUtc(Path.Combine(dir, "a.txt"), DateTime.UtcNow.AddMinutes(-5));

        var result = await _sweeper.SweepAsync(Never, CancellationToken.None);

        Assert.True(Directory.Exists(dir));
        Assert.Equal(1, result.SkippedFresh);
        Assert.Equal(0, result.Removed);
    }

    [Fact]
    public async Task Sweep_DoesNotAskActivityForFreshRuns()
    {
        MakeRun(Guid.NewGuid(), TimeSpan.FromHours(1));
        var asked = 0;

        await _sweeper.SweepAsync(
            (_, _) =>
            {
                asked++;
                return Task.FromResult(false);
            },
            CancellationToken.None
        );

        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task Sweep_IgnoresEntriesThatAreNotRunGuidDirectories()
    {
        var runs = Path.Combine(_tmp.Sub("root"), "runs");
        var foreign = Path.Combine(runs, "not-a-guid");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "keep.txt"), "x");
        var dashed = Path.Combine(runs, Guid.NewGuid().ToString("D"));
        Directory.CreateDirectory(dashed);
        File.WriteAllText(Path.Combine(runs, "loose-file.txt"), "x");
        Age(foreign, TimeSpan.FromHours(100));
        Age(dashed, TimeSpan.FromHours(100));

        var result = await _sweeper.SweepAsync(Never, CancellationToken.None);

        Assert.True(Directory.Exists(foreign));
        Assert.True(Directory.Exists(dashed));
        Assert.True(File.Exists(Path.Combine(runs, "loose-file.txt")));
        Assert.Equal(WorkspaceSweepResult.Empty, result);
    }

    [Fact]
    public async Task Sweep_DoesNotTouchRepoCache()
    {
        var repo = Path.Combine(_tmp.Sub("root"), "repos", "abc123");
        Directory.CreateDirectory(repo);
        File.WriteAllText(Path.Combine(repo, "cached.txt"), "x");
        Age(repo, TimeSpan.FromHours(500));
        MakeRun(Guid.NewGuid(), TimeSpan.FromHours(48));

        await _sweeper.SweepAsync(Never, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(repo, "cached.txt")));
    }

    [Fact]
    public async Task Sweep_ActivityCheckFails_KeepsWorkspace()
    {
        var id = Guid.NewGuid();
        MakeRun(id, TimeSpan.FromHours(48));

        var result = await _sweeper.SweepAsync(
            (_, _) => throw new InvalidOperationException("db down"),
            CancellationToken.None
        );

        Assert.True(Directory.Exists(RunDir(id)));
        Assert.Equal(1, result.SkippedActive);
    }

    [Fact]
    public async Task Sweep_RetentionDisabled_DoesNothing()
    {
        var id = Guid.NewGuid();
        MakeRun(id, TimeSpan.FromHours(1000));
        _options.RetentionHours = 0;

        var result = await _sweeper.SweepAsync(Never, CancellationToken.None);

        Assert.True(Directory.Exists(RunDir(id)));
        Assert.Equal(WorkspaceSweepResult.Empty, result);
    }

    [Fact]
    public async Task Sweep_NoRunsDirectory_ReturnsEmpty()
    {
        Assert.Equal(
            WorkspaceSweepResult.Empty,
            await _sweeper.SweepAsync(Never, CancellationToken.None)
        );
    }

    [Fact]
    public async Task Sweep_RemovesReadOnlyFiles()
    {
        var id = Guid.NewGuid();
        var dir = MakeRun(id, TimeSpan.FromHours(48));
        var readOnly = Path.Combine(dir, "locked.txt");
        File.WriteAllText(readOnly, "x");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        Age(dir, TimeSpan.FromHours(48));

        var result = await _sweeper.SweepAsync(Never, CancellationToken.None);

        Assert.False(Directory.Exists(dir));
        Assert.Equal(1, result.Removed);
    }

    [Fact]
    public async Task Sweep_ExpiredGitWorktree_IsRemovedAndMetadataPruned()
    {
        var origin = _tmp.Sub("origin");
        GitTestHelper.CreateRepo(origin);
        var provisioner = new GitWorkspaceProvisioner(Options.Create(_options));
        var ws = await provisioner.ProvisionAsync(
            new WorkspaceRequest(Guid.NewGuid(), GitTestHelper.FileUrl(origin), "main", "ai/p/old"),
            CancellationToken.None
        );
        Assert.Contains("old", GitTestHelper.Git(ws.RepoPath, "worktree", "list"));
        await ws.Lifetime!.DisposeAsync(); // an orphan no longer has a live process holding its usage handle
        Age(ws.Path, TimeSpan.FromHours(48));

        var result = await _sweeper.SweepAsync(Never, CancellationToken.None);

        Assert.Equal(1, result.Removed);
        Assert.False(Directory.Exists(ws.Path));
        Assert.DoesNotContain("runs", GitTestHelper.Git(ws.RepoPath, "worktree", "list"));
    }

    [Fact]
    public void RootProbe_WritableRoot_IsOkAndCreatesLayout()
    {
        var root = _tmp.Sub("probe");

        var (ok, error) = WorkspaceRootProbe.Verify(root);

        Assert.True(ok, error);
        Assert.True(Directory.Exists(Path.Combine(root, "runs")));
        Assert.True(Directory.Exists(Path.Combine(root, "repos")));
        Assert.Empty(Directory.EnumerateFiles(root));
    }

    [Fact]
    public void RootProbe_RootUnderAFile_ReportsClearError()
    {
        var file = _tmp.Sub("afile");
        File.WriteAllText(file, "x");

        var (ok, error) = WorkspaceRootProbe.Verify(Path.Combine(file, "workspaces"));

        Assert.False(ok);
        Assert.Contains("không ghi được", error);
    }

    // ---- WorkspaceCleanupService: trạng thái WorkRequest trong DB quyết định có dọn hay không ----

    private (WorkspaceCleanupService Service, WorkRepository Repo) NewService()
    {
        var dbName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddScoped<IWorkRepository, WorkRepository>();
        var provider = services.BuildServiceProvider();
        var repo = new WorkRepository(provider.GetRequiredService<AppDbContext>());
        var service = new WorkspaceCleanupService(
            _sweeper,
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(_options),
            NullLogger<WorkspaceCleanupService>.Instance
        );
        return (service, repo);
    }

    [Fact]
    public async Task CleanupService_KeepsRunningAndCancelling_RemovesFinishedAndUnknown()
    {
        var (service, repo) = NewService();

        async Task<Guid> Request(Action<WorkRequest> transition)
        {
            var w = new WorkRequest(Guid.NewGuid(), "t", "d");
            transition(w);
            await repo.AddAsync(w, CancellationToken.None);
            MakeRun(w.Id, TimeSpan.FromHours(48));
            return w.Id;
        }

        var running = await Request(w => w.MarkRunning());
        var cancelling = await Request(w =>
        {
            w.MarkRunning();
            w.RequestCancel();
        });
        var completed = await Request(w =>
        {
            w.MarkRunning();
            w.MarkCompleted("ok");
        });
        var failed = await Request(w =>
        {
            w.MarkRunning();
            w.MarkFailed("boom");
        });
        var unknown = Guid.NewGuid();
        MakeRun(unknown, TimeSpan.FromHours(48));

        var result = await service.SweepOnceAsync(CancellationToken.None);

        Assert.True(Directory.Exists(RunDir(running)));
        Assert.True(Directory.Exists(RunDir(cancelling)));
        Assert.False(Directory.Exists(RunDir(completed)));
        Assert.False(Directory.Exists(RunDir(failed)));
        Assert.False(Directory.Exists(RunDir(unknown)));
        Assert.Equal(3, result.Removed);
        Assert.Equal(2, result.SkippedActive);
    }
}
