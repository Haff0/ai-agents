using Hrm.Application.Abstractions.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Workspace;

public sealed record WorkspaceUsage(
    long ReposBytes,
    long RunsBytes,
    int EvictedRepos,
    int GarbageCollected
);

/// <summary>Admission and maintenance limits; active work is never removed to satisfy a quota.</summary>
public sealed class WorkspaceQuota(IOptions<WorkspaceOptions> options, TimeProvider? time = null)
{
    public async Task<WorkspaceUsage> EnforceAsync(
        string? excludeRepo,
        bool admission,
        bool gc,
        CancellationToken ct
    )
    {
        var o = options.Value;
        o.Validate();
        var root = Path.GetFullPath(o.RootPath);
        var repos = WorkspaceFiles.Safe(root, Path.Combine(root, "repos"));
        var runs = WorkspaceFiles.Safe(root, Path.Combine(root, "runs"));
        Directory.CreateDirectory(root);
        await using var quotaLock = await FileLock.AcquireAsync(
            WorkspaceFiles.LockPath(root, root, "quota"),
            TimeSpan.FromSeconds(o.GitTimeoutSeconds),
            ct
        );
        var pass = new QuotaPass(
            o,
            root,
            excludeRepo,
            gc,
            (time ?? TimeProvider.System).GetUtcNow().UtcDateTime,
            WorkspaceFiles.Size(repos)
        );
        foreach (var candidate in OldestFirst(root, repos))
        {
            ct.ThrowIfCancellationRequested();
            await MaintainRepoAsync(pass, candidate, ct);
        }
        // Measure again after Git auto-GC and concurrent active workspace changes.
        var repoBytes = WorkspaceFiles.Size(repos);
        var runBytes = WorkspaceFiles.Size(runs);
        WorkspaceMetrics.SetUsage(repoBytes, runBytes);
        if (admission && (repoBytes > o.MaxReposBytes || runBytes > o.MaxRunsBytes))
        {
            WorkspaceMetrics.Blocked.Add(1);
            throw new WorkspaceException(
                "Workspace disk quota exceeded; active workspaces are retained. Wait for cleanup or increase storage."
            );
        }
        return new(repoBytes, runBytes, pass.Evicted, pass.Collected);
    }

    /// <summary>Trạng thái một lượt bảo trì: tùy chọn, mốc thời gian, dung lượng repo còn lại và số repo đã xoá/gc.</summary>
    private sealed class QuotaPass(
        WorkspaceOptions options,
        string root,
        string? excludeRepo,
        bool gc,
        DateTime now,
        long repoBytes
    )
    {
        public WorkspaceOptions Options { get; } = options;
        public string Root { get; } = root;
        public string? ExcludeRepo { get; } = excludeRepo;
        public bool Gc { get; } = gc;
        public DateTime Now { get; } = now;
        public long RepoBytes { get; set; } = repoBytes;
        public int Evicted { get; set; }
        public int Collected { get; set; }
    }

    private static List<string> OldestFirst(string root, string repos) =>
        WorkspaceFiles
            .Entries(repos, false)
            .Select(path => new
            {
                Path = path,
                LastUsed = File.Exists(WorkspaceFiles.Marker(root, path, "used"))
                    ? File.GetLastWriteTimeUtc(WorkspaceFiles.Marker(root, path, "used"))
                    : Directory.GetLastWriteTimeUtc(path),
            })
            .OrderBy(x => x.LastUsed)
            .ThenBy(x => x.Path)
            .Select(x => x.Path)
            .ToList();

    private async Task MaintainRepoAsync(QuotaPass pass, string candidate, CancellationToken ct)
    {
        var root = pass.Root;
        var repo = WorkspaceFiles.Safe(root, candidate);
        if (string.Equals(repo, pass.ExcludeRepo, WorkspaceFiles.Comparison))
            return;
        await using var repoLock = WorkspaceFiles.TryLock(
            WorkspaceFiles.LockPath(root, repo, "repo")
        );
        if (repoLock == null)
            return;
        WorkspaceFiles.Safe(root, Path.Combine(repo, ".git"));
        if (await HasActiveWorktreeAsync(pass.Options, repo, ct))
            return;
        if (pass.RepoBytes > pass.Options.MaxReposBytes)
            Evict(pass, repo);
        else if (pass.Gc)
            await CollectGarbageAsync(pass, repo, ct);
    }

    /// <summary>Repo còn worktree đang tồn tại ngoài chính nó (hoặc không liệt kê được) thì không được động tới.</summary>
    private static async Task<bool> HasActiveWorktreeAsync(
        WorkspaceOptions o,
        string repo,
        CancellationToken ct
    )
    {
        var list = await GitRunner.RunAsync(
            o.GitExecutable,
            repo,
            new[] { "worktree", "list", "--porcelain" },
            ct,
            o.GitTimeoutSeconds,
            maxOutputChars: 65536
        );
        return !list.Ok
            || list.OutputTruncated
            || list.StdOut.Split('\n')
                .Where(l => l.StartsWith("worktree "))
                .Select(l => l[9..].TrimEnd('\r'))
                .Any(p =>
                    !string.Equals(Path.GetFullPath(p), repo, WorkspaceFiles.Comparison)
                    && Directory.Exists(p)
                );
    }

    private static void Evict(QuotaPass pass, string repo)
    {
        var size = WorkspaceFiles.Size(repo);
        WorkspaceFiles.Delete(repo);
        pass.RepoBytes -= size;
        pass.Evicted++;
        File.Delete(WorkspaceFiles.Marker(pass.Root, repo, "used"));
        File.Delete(WorkspaceFiles.Marker(pass.Root, repo, "gc"));
    }

    private static async Task CollectGarbageAsync(QuotaPass pass, string repo, CancellationToken ct)
    {
        var o = pass.Options;
        var marker = WorkspaceFiles.Marker(pass.Root, repo, "gc");
        if (
            File.Exists(marker)
            && pass.Now - File.GetLastWriteTimeUtc(marker) < TimeSpan.FromHours(o.GcIntervalHours)
        )
            return;
        var result = await GitRunner.RunAsync(
            o.GitExecutable,
            repo,
            new[] { "gc", "--auto" },
            ct,
            o.GitTimeoutSeconds
        );
        if (!result.Ok)
            return;
        File.WriteAllText(marker, pass.Now.ToString("O"));
        File.SetLastWriteTimeUtc(marker, pass.Now);
        pass.Collected++;
    }
}
