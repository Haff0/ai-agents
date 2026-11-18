using System.Diagnostics.Metrics;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Hrm.Tests.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Tests.Workspace;

[Collection("WorkspaceLifecycle")]
public sealed class WorkspaceLifecycleTests : IDisposable
{
    private readonly TempDir temp = new();
    private readonly WorkspaceOptions options;
    private readonly string origin;
    private readonly string url;
    private readonly List<AppWorkspace> live = new();
    private GitWorkspaceProvisioner Provisioner => new(Options.Create(options));

    public WorkspaceLifecycleTests()
    {
        origin = temp.Sub("origin");
        GitTestHelper.CreateRepo(origin);
        url = GitTestHelper.FileUrl(origin);
        GitTestHelper.Git(origin, "config", "uploadpack.allowFilter", "true");
        options = new() { RootPath = temp.Sub("root"), AllowFileRepos = true };
    }

    private async Task<AppWorkspace> Provision(
        string? remote = null,
        Guid? id = null,
        string? ns = null,
        Guid? owner = null
    )
    {
        var work = await Provisioner.ProvisionAsync(
            new(
                id ?? Guid.NewGuid(),
                remote ?? url,
                "main",
                "ai/test/" + Guid.NewGuid().ToString("N"),
                ns,
                owner
            ),
            default
        );
        lock (live)
            live.Add(work);
        return work;
    }

    public void Dispose()
    {
        foreach (var work in live)
            Provisioner.CleanupAsync(work, default).GetAwaiter().GetResult();
        temp.Dispose();
    }

    private void Commit(string relative, string text)
    {
        var path = Path.Combine(origin, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        GitTestHelper.Git(origin, "add", "-A");
        GitTestHelper.Git(origin, "commit", "-m", "fixture");
    }

    private static void Age(string dir)
    {
        var past = DateTime.UtcNow.AddDays(-5);
        foreach (var p in Directory.EnumerateFileSystemEntries(dir))
            File.SetLastWriteTimeUtc(p, past);
        Directory.SetLastWriteTimeUtc(dir, past);
    }

    private WorkspaceQuota Quota(TimeProvider? time = null) => new(Options.Create(options), time);

    private WorkspaceSweeper Sweeper() =>
        new(Options.Create(options), NullLogger<WorkspaceSweeper>.Instance);

    private static long Bytes(string dir) =>
        Directory
            .EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);

    [Fact]
    public async Task OldCleanupHandleCannotDeleteNewWorkspaceWithSameId()
    {
        var id = Guid.NewGuid();
        var old = await Provision(id: id);
        await Provisioner.CleanupAsync(old, default);
        var replacement = await Provision(id: id);
        await Provisioner.CleanupAsync(old, default);
        Assert.True(File.Exists(Path.Combine(replacement.Path, "src/a.cs")));
    }

    [Fact]
    public async Task LfsPolicyReportsClearlyEvenWhenHostFilterCommandIsUnavailable()
    {
        var work = await Provision();
        await Provisioner.CleanupAsync(work, default);
        GitTestHelper.Git(work.RepoPath, "config", "filter.lfs.process", "missing-hrm-lfs-command");
        GitTestHelper.Git(work.RepoPath, "config", "filter.lfs.required", "true");
        Commit(".gitattributes", "*.bin filter=lfs\n");
        Commit("data.bin", "version https://git-lfs.github.com/spec/v1\noid sha256:abc\nsize 1\n");
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => Provision());
        Assert.Contains("Lfs=reject", error.Message);
    }

    [WorkspaceSymlinkFact]
    public async Task FailedProvisionDoesNotPruneThroughLinkedGitMetadata()
    {
        var work = await Provision();
        await Provisioner.CleanupAsync(work, default);
        var saved = temp.Sub("saved-git");
        Directory.Move(Path.Combine(work.RepoPath, ".git"), saved);
        var stale = Path.Combine(saved, "worktrees", "stale");
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, "gitdir"), temp.Sub("missing/.git"));
        Directory.CreateSymbolicLink(Path.Combine(work.RepoPath, ".git"), saved);
        await Assert.ThrowsAsync<WorkspaceException>(() => Provision());
        Assert.True(Directory.Exists(stale));
    }

    [WorkspaceSymlinkFact]
    public async Task LinkedCacheAncestorIsRejectedWithoutTouchingTarget()
    {
        var outside = temp.Sub("outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "sentinel"), "safe");
        Directory.CreateDirectory(options.RootPath);
        Directory.CreateSymbolicLink(Path.Combine(options.RootPath, "repos"), outside);
        await Assert.ThrowsAsync<WorkspaceException>(() => Provision());
        Assert.Equal("safe", File.ReadAllText(Path.Combine(outside, "sentinel")));
        Assert.Single(Directory.GetFileSystemEntries(outside));
    }

    [WorkspaceSymlinkFact]
    public async Task CleanupAndQuotaNeverFollowNestedLinkTargets()
    {
        var target = temp.Sub("external-target");
        using (var f = File.Create(target))
            f.SetLength(50L * 1024 * 1024);
        File.SetAttributes(target, FileAttributes.ReadOnly);
        var attributes = File.GetAttributes(target);
        File.CreateSymbolicLink(Path.Combine(origin, "external-link"), target);
        GitTestHelper.Git(origin, "add", "-A");
        GitTestHelper.Git(origin, "commit", "-m", "link fixture");
        options.MaxRunsBytes = 1024 * 1024;
        var work = await Provision();
        await Provisioner.CleanupAsync(work, default);
        Assert.True(File.Exists(target));
        Assert.Equal(attributes, File.GetAttributes(target));
        Assert.Equal(50L * 1024 * 1024, new FileInfo(target).Length);
    }

    [Theory]
    [InlineData(CloneStrategy.Partial)]
    [InlineData(CloneStrategy.Shallow)]
    [InlineData(CloneStrategy.Full)]
    public async Task CloneStrategiesCheckoutCorrectCommit(CloneStrategy strategy)
    {
        Commit("second.txt", "second");
        Commit("third.txt", "third");
        options.Clone.Strategy = strategy;
        options.Clone.Depth = 1;
        var work = await Provision();
        Assert.Equal("third", File.ReadAllText(Path.Combine(work.Path, "third.txt")));
        Assert.Equal(GitTestHelper.Git(origin, "rev-parse", "HEAD").Trim(), work.BaseCommit);
        if (strategy == CloneStrategy.Shallow)
            Assert.Equal(
                "1",
                GitTestHelper.Git(work.RepoPath, "rev-list", "--count", "HEAD").Trim()
            );
        if (strategy == CloneStrategy.Partial)
            Assert.Equal(
                "true",
                GitTestHelper.Git(work.RepoPath, "config", "remote.origin.promisor").Trim()
            );
    }

    [Fact]
    public async Task IndependentProvisionersOfSameRepoFinishWhileBothRunLifetimesAreHeld()
    {
        var results = await Task.WhenAll(Provision(), Provision());
        Assert.Equal(results[0].RepoPath, results[1].RepoPath);
        Assert.NotEqual(results[0].Path, results[1].Path);
        Assert.All(results, w => Assert.True(File.Exists(Path.Combine(w.Path, "src/a.cs"))));
    }

    [Fact]
    public async Task BoundProfileUrlOverridesGlobalCloneStrategy()
    {
        Commit("second.txt", "second");
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Workspace:RepoProfiles:0:RepoUrl"] = url,
                    ["Workspace:RepoProfiles:0:CloneStrategy"] = "Shallow",
                    ["Workspace:RepoProfiles:0:Depth"] = "1",
                }
            )
            .Build();
        cfg.GetSection("Workspace").Bind(options);
        var work = await Provision();
        Assert.Equal("1", GitTestHelper.Git(work.RepoPath, "rev-list", "--count", "HEAD").Trim());
    }

    [Fact]
    public async Task ShallowCacheCanBeUpgradedAndHistoricalCommitProvisioned()
    {
        var old = GitTestHelper.Git(origin, "rev-parse", "HEAD").Trim();
        Commit("second.txt", "second");
        options.Clone.Strategy = CloneStrategy.Shallow;
        options.Clone.Depth = 1;
        var first = await Provision();
        await Provisioner.CleanupAsync(first, default);
        options.Clone.Strategy = CloneStrategy.Full;
        var work = await Provisioner.ProvisionAsync(
            new(Guid.NewGuid(), url, old, "ai/test/history"),
            default
        );
        live.Add(work);
        Assert.Equal(old, work.BaseCommit);
        Assert.False(File.Exists(Path.Combine(work.RepoPath, ".git/shallow")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LfsRejectDetectsRootAndNestedAttributesAndCleansRejectedWorktree(bool nested)
    {
        Commit(
            nested ? "assets/.gitattributes" : ".gitattributes",
            "*.bin filter=lfs diff=lfs merge=lfs -text\n"
        );
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => Provision());
        Assert.Contains("Lfs=reject", error.Message);
        Assert.Empty(Directory.GetDirectories(Path.Combine(options.RootPath, "runs")));
    }

    [Fact]
    public async Task LfsFetchRejectsRepositoryControlledEndpointBeforeDownload()
    {
        Commit(".gitattributes", "*.bin filter=lfs\n");
        Commit(".lfsconfig", "[lfs]\nurl = https://unused.invalid/lfs\n");
        options.RepoProfiles.Add(new() { RepoUrl = url, Lfs = "fetch" });
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => Provision());
        Assert.Contains(".lfsconfig", error.Message);
    }

    [Theory]
    [InlineData("none", false)]
    [InlineData("recursive", true)]
    public async Task SubmodulePolicyIsExplicit(string mode, bool expected)
    {
        var module = temp.Sub("module");
        GitTestHelper.CreateRepo(module);
        GitTestHelper.Git(
            origin,
            "-c",
            "protocol.file.allow=always",
            "submodule",
            "add",
            GitTestHelper.FileUrl(module),
            "modules/demo"
        );
        GitTestHelper.Git(origin, "commit", "-m", "submodule");
        options.RepoProfiles.Add(new() { RepoUrl = url, Submodules = mode });
        var work = await Provision();
        Assert.Equal(expected, File.Exists(Path.Combine(work.Path, "modules/demo/src/a.cs")));
    }

    [Fact]
    public async Task LiveLeasePreventsAgeBasedReclaimAndDuplicateProvision()
    {
        var id = Guid.NewGuid();
        var work = await Provision(id: id);
        Age(work.Path);
        var result = await Sweeper().SweepAsync((_, _) => Task.FromResult(false), default);
        Assert.Equal(1, result.SkippedActive);
        Assert.True(Directory.Exists(work.Path));
        await Assert.ThrowsAsync<WorkspaceException>(() => Provision(id: id));
        Assert.True(Directory.Exists(work.Path));
    }

    [Fact]
    public async Task ReleasedOrphanUsesParentOwnershipAndFailClosedLookupThenPrunes()
    {
        var owner = Guid.NewGuid();
        var work = await Provision(ns: "aaaaaaaaaaaaaaaa-bbbbbbbbbbbbbbbb", owner: owner);
        await work.Lifetime!.DisposeAsync();
        Age(work.Path);
        Guid asked = default;
        var active = await Sweeper()
            .SweepAsync(
                (id, _) =>
                {
                    asked = id;
                    return Task.FromResult(true);
                },
                default
            );
        Assert.Equal(owner, asked);
        Assert.Equal(1, active.SkippedActive);
        var failed = await Sweeper()
            .SweepAsync((_, _) => throw new IOException("database unavailable"), default);
        Assert.Equal(1, failed.SkippedActive);
        Assert.True(Directory.Exists(work.Path));
        var removed = await Sweeper().SweepAsync((_, _) => Task.FromResult(false), default);
        Assert.Equal(1, removed.Removed);
        Assert.False(Directory.Exists(work.Path));
        Assert.DoesNotContain(
            work.Path,
            GitTestHelper.Git(work.RepoPath, "worktree", "list", "--porcelain")
        );
        Assert.Equal(
            0,
            (await Sweeper().SweepAsync((_, _) => Task.FromResult(false), default)).Removed
        );
    }

    [Fact]
    public async Task QuotaEvictsOldestInactiveCacheAndProtectsLiveWorktree()
    {
        var old = await Provision();
        await Provisioner.CleanupAsync(old, default);
        var secondOrigin = temp.Sub("second-origin");
        GitTestHelper.CreateRepo(secondOrigin);
        var second = await Provision(GitTestHelper.FileUrl(secondOrigin));
        await Provisioner.CleanupAsync(second, default);
        var liveOrigin = temp.Sub("live-origin");
        GitTestHelper.CreateRepo(liveOrigin);
        var active = await Provision(GitTestHelper.FileUrl(liveOrigin));
        var key = Convert
            .ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(
                        OperatingSystem.IsWindows()
                            ? Path.GetFullPath(old.RepoPath).ToUpperInvariant()
                            : Path.GetFullPath(old.RepoPath)
                    )
                )
            )
            .ToLowerInvariant();
        File.SetLastWriteTimeUtc(
            Path.Combine(options.RootPath, ".metadata", key + ".used"),
            DateTime.UtcNow.AddDays(-10)
        );
        options.MaxReposBytes = Bytes(second.RepoPath) + Bytes(active.RepoPath) + 1;
        var result = await Quota().EnforceAsync(null, true, false, default);
        Assert.Equal(1, result.EvictedRepos);
        Assert.False(Directory.Exists(old.RepoPath));
        Assert.True(Directory.Exists(second.RepoPath));
        Assert.True(Directory.Exists(active.Path));
        Assert.Equal(Bytes(Path.Combine(options.RootPath, "repos")), result.ReposBytes);
    }

    [Fact]
    public async Task QuotaCannotEvictActiveCacheAndRefusesNewWorkWithoutDeletingActiveRun()
    {
        var active = await Provision();
        options.MaxReposBytes = 1;
        var maintenance = await Quota().EnforceAsync(null, false, false, default);
        Assert.Equal(0, maintenance.EvictedRepos);
        await Assert.ThrowsAsync<WorkspaceException>(() => Provision());
        Assert.True(Directory.Exists(active.Path));
    }

    [Fact]
    public async Task OversizedCheckoutIsRejectedAndCleaned()
    {
        options.MaxRunsBytes = 1;
        await Assert.ThrowsAsync<WorkspaceException>(() => Provision());
        Assert.Empty(Directory.GetDirectories(Path.Combine(options.RootPath, "runs")));
    }

    [Fact]
    public async Task InactiveGcIsPeriodicAndPublishesByteMetrics()
    {
        var work = await Provision();
        await Provisioner.CleanupAsync(work, default);
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var quota = Quota(clock);
        var names = new List<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (i, l) =>
        {
            if (i.Meter.Name == "Hrm" && i.Name.StartsWith("hrm.workspace"))
                l.EnableMeasurementEvents(i);
        };
        listener.SetMeasurementEventCallback<long>((i, m, t, s) => names.Add(i.Name));
        listener.Start();
        Assert.Equal(1, (await quota.EnforceAsync(null, false, true, default)).GarbageCollected);
        Assert.Equal(0, (await quota.EnforceAsync(null, false, true, default)).GarbageCollected);
        clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(1, (await quota.EnforceAsync(null, false, true, default)).GarbageCollected);
        listener.RecordObservableInstruments();
        Assert.Contains("hrm.workspace.bytes", names);
    }

    [Theory]
    [InlineData("depth")]
    [InlineData("quota")]
    [InlineData("submodule")]
    [InlineData("duplicate")]
    public void InvalidOptionsFailClearly(string field)
    {
        if (field == "depth")
            options.Clone.Depth = 0;
        if (field == "quota")
            options.MaxRunsBytes = 0;
        if (field == "submodule")
            options.RepoProfiles.Add(new() { RepoUrl = url, Submodules = "maybe" });
        if (field == "duplicate")
        {
            options.RepoProfiles.Add(new() { RepoUrl = url });
            options.RepoProfiles.Add(new() { RepoUrl = url });
        }
        Assert.Throws<WorkspaceException>(() =>
            new GitWorkspaceProvisioner(Options.Create(options))
        );
    }
}

internal sealed class WorkspaceSymlinkFactAttribute : FactAttribute
{
    public WorkspaceSymlinkFactAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "Unix symlink fixture; Windows junction acceptance is deferred.";
    }
}

// Real Git processes and process-global workspace metrics must not contend with unrelated timeout fixtures.
[CollectionDefinition("WorkspaceLifecycle", DisableParallelization = true)]
public sealed class WorkspaceLifecycleCollection { }
