using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Workspace;
using Microsoft.Extensions.Options;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Infrastructure.Workspace;

public sealed class GitWorkspaceProvisioner : IWorkspaceProvisioner
{
    private static readonly Regex BranchNameRegex = new(
        @"^ai/[A-Za-z0-9._/-]+$",
        RegexOptions.Compiled
    );
    private static readonly Regex BaseBranchRegex = new(
        @"^[A-Za-z0-9._/-]+$",
        RegexOptions.Compiled
    );
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        string,
        SemaphoreSlim
    > RepoLocks = new();

    private readonly WorkspaceOptions _options;
    private readonly WorkspaceQuota _quota;

    public GitWorkspaceProvisioner(IOptions<WorkspaceOptions> options, WorkspaceQuota? quota = null)
    {
        _options = options.Value;
        _options.Validate();
        _quota = quota ?? new WorkspaceQuota(options);
    }

    public async Task<AppWorkspace> ProvisionAsync(
        WorkspaceRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        var provisionClock = System.Diagnostics.Stopwatch.StartNew();
        var repoUrl = ValidateRepoUrl(request.RepoUrl);
        ValidateBranchName(request.BranchName);
        ValidateBaseBranch(request.BaseBranch);

        var profile =
            _options.RepoProfiles.SingleOrDefault(p => p.RepoUrl == repoUrl) ?? new RepoProfile();
        var strategy = profile.CloneStrategy ?? _options.Clone.Strategy;
        var ns = ValidateNamespace(request.Namespace);

        var (root, repoPath, runPath) = ResolvePaths(request, repoUrl, ns);
        Directory.CreateDirectory(Path.GetDirectoryName(repoPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(runPath)!);
        var plan = new ProvisionPlan(request, root, repoUrl, repoPath, runPath, profile, strategy);

        await using var runGate = await FileLock.AcquireAsync(
            WorkspaceFiles.LockPath(root, runPath, "prepare"),
            TimeSpan.FromSeconds(_options.GitTimeoutSeconds),
            cancellationToken
        );
        var lifetime =
            WorkspaceFiles.TryLock(WorkspaceFiles.LockPath(root, runPath, "use"))
            ?? throw new WorkspaceException("Workspace is already in use.");
        try
        {
            await _quota.EnforceAsync(repoPath, admission: true, gc: false, cancellationToken);
            WorkspaceFiles.WriteOwner(
                root,
                runPath,
                request.OwnerWorkRequestId ?? request.WorkRequestId,
                repoPath
            );
            await CreateWorktreeAsync(plan, cancellationToken);

            // Blob materialization and checkout can fetch from the promisor remote; keep that outside the repo lock.
            await GitAsync(runPath, cancellationToken, "reset", "--hard", "HEAD");
            await ApplyProfileAsync(root, repoPath, runPath, profile, cancellationToken);
            await _quota.EnforceAsync(repoPath, admission: true, gc: false, cancellationToken);
            var head = await GitAsync(runPath, cancellationToken, "rev-parse", "HEAD");
            RecordProvision(provisionClock, strategy, "succeeded");
            return new AppWorkspace(runPath, request.BranchName, head.StdOut.Trim(), repoPath)
            {
                Lifetime = lifetime,
            };
        }
        catch
        {
            RecordProvision(provisionClock, strategy, "failed");
            try
            {
                await CleanupCoreAsync(
                    new AppWorkspace(runPath, request.BranchName, "", repoPath),
                    CancellationToken.None
                );
            }
            finally
            {
                await lifetime.DisposeAsync();
            }
            throw;
        }
    }

    /// <summary>Mọi thứ của một lần cấp workspace sau khi đã kiểm tra đầu vào: yêu cầu, đường dẫn, profile và chiến lược clone.</summary>
    private sealed record ProvisionPlan(
        WorkspaceRequest Request,
        string Root,
        string RepoUrl,
        string RepoPath,
        string RunPath,
        RepoProfile Profile,
        CloneStrategy Strategy
    );

    private (string Root, string RepoPath, string RunPath) ResolvePaths(
        WorkspaceRequest request,
        string repoUrl,
        string? ns
    )
    {
        var root = Path.GetFullPath(_options.RootPath);
        var repoPath = EnsureInside(
            root,
            ns is null
                ? Path.Combine(root, "repos", Hash(repoUrl))
                : Path.Combine(root, "repos", ns, Hash(repoUrl))
        );
        var runPath = EnsureInside(
            root,
            ns is null
                ? Path.Combine(root, "runs", request.WorkRequestId.ToString("N"))
                : Path.Combine(root, "runs", ns, request.WorkRequestId.ToString("N"))
        );
        return (root, repoPath, runPath);
    }

    private static void RecordProvision(
        System.Diagnostics.Stopwatch clock,
        CloneStrategy strategy,
        string status
    ) =>
        WorkspaceMetrics.Provision.Record(
            clock.Elapsed.TotalSeconds,
            new KeyValuePair<string, object?>("strategy", strategy.ToString()),
            new KeyValuePair<string, object?>("status", status)
        );

    /// <summary>Đồng bộ repo cache và tạo worktree của run, giữ khoá repo trong process và giữa các process.</summary>
    private async Task CreateWorktreeAsync(ProvisionPlan plan, CancellationToken ct)
    {
        var root = plan.Root;
        var repoPath = plan.RepoPath;
        var gate = RepoLocks.GetOrAdd(repoPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            WorkspaceFiles.Safe(root, Path.Combine(repoPath, ".git"));
            // Nhiều Worker (nhiều process, plan 013) có thể dùng chung một volume workspaces: git clone/fetch/worktree add
            // chồng nhau trên cùng một repo cache không an toàn, nên khoá thêm bằng file giữa các process.
            await using var processLock = await FileLock.AcquireAsync(
                WorkspaceFiles.LockPath(root, repoPath, "repo"),
                TimeSpan.FromSeconds(Math.Max(30, _options.GitTimeoutSeconds)),
                ct
            );

            await RemoveStaleRunAsync(plan, ct);
            await SyncRepoCacheAsync(plan, ct);
            WorkspaceFiles.TouchRepo(root, repoPath);

            await ExcludeAiRunAsync(repoPath, ct);

            var startPoint = await ResolveStartPointAsync(plan.Request.BaseBranch, repoPath, ct);
            await DeleteLeftoverBranchAsync(plan.Request.BranchName, repoPath, ct);
            await GitAsync(
                repoPath,
                ct,
                "worktree",
                "add",
                "--no-checkout",
                "--no-track",
                "-b",
                plan.Request.BranchName,
                plan.RunPath,
                startPoint
            );
        }
        finally
        {
            gate.Release();
        }
    }

    // Thư mục run còn sót = run trước của chính WorkRequest này bị bỏ dở (Worker chết giữa chừng, đã được thu hồi lease).
    // Mỗi WorkRequest chỉ có một chủ lease nên không có run sống song song cùng id: dọn rồi tạo lại.
    private async Task RemoveStaleRunAsync(ProvisionPlan plan, CancellationToken ct)
    {
        var repoPath = plan.RepoPath;
        var runPath = plan.RunPath;
        if (!Directory.Exists(runPath))
            return;
        if (Directory.Exists(Path.Combine(repoPath, ".git")))
            await TryGitAsync(repoPath, ct, "worktree", "remove", "--force", runPath);
        if (Directory.Exists(runPath))
            DeleteDirectory(runPath);
        if (Directory.Exists(Path.Combine(repoPath, ".git")))
            await TryGitAsync(repoPath, ct, "worktree", "prune");
    }

    /// <summary>Clone lần đầu hoặc fetch vào repo cache theo chiến lược (Full/Partial/Shallow).</summary>
    private async Task SyncRepoCacheAsync(ProvisionPlan plan, CancellationToken ct)
    {
        var repoPath = plan.RepoPath;
        var strategy = plan.Strategy;
        if (Directory.Exists(repoPath) && !Directory.Exists(Path.Combine(repoPath, ".git")))
            DeleteDirectory(repoPath); // recover a clone interrupted before its repository was initialized
        var cloneArgs = new List<string> { "clone", "--no-checkout" };
        var fetchArgs = new List<string> { "fetch", "--prune" };
        if (strategy == CloneStrategy.Partial)
        {
            cloneArgs.Add("--filter=blob:none");
            fetchArgs.Add("--filter=blob:none");
        }
        if (strategy == CloneStrategy.Shallow)
        {
            var depth = (plan.Profile.Depth ?? _options.Clone.Depth).ToString(
                System.Globalization.CultureInfo.InvariantCulture
            );
            cloneArgs.AddRange(new[] { "--depth", depth, "--no-single-branch" });
            fetchArgs.AddRange(new[] { "--depth", depth });
        }
        else if (
            Directory.Exists(Path.Combine(repoPath, ".git"))
            && File.Exists(Path.Combine(repoPath, ".git", "shallow"))
        )
            fetchArgs.Add("--unshallow");
        if (strategy == CloneStrategy.Partial && Directory.Exists(Path.Combine(repoPath, ".git")))
        {
            await GitAsync(repoPath, ct, "config", "remote.origin.promisor", "true");
            await GitAsync(repoPath, ct, "config", "remote.origin.partialclonefilter", "blob:none");
        }
        fetchArgs.Add("origin");
        if (Directory.Exists(Path.Combine(repoPath, ".git")))
            await GitAsync(repoPath, ct, fetchArgs.ToArray());
        else
        {
            cloneArgs.AddRange(new[] { "--", plan.RepoUrl, repoPath });
            await GitAsync(plan.Root, ct, cloneArgs.ToArray());
        }
    }

    /// <summary>Commit thực sự để tạo worktree: ưu tiên <c>origin/&lt;nhánh&gt;</c>, hoặc fetch riêng khi nhánh gốc là một commit hash.</summary>
    private async Task<string> ResolveStartPointAsync(
        string baseBranch,
        string repoPath,
        CancellationToken ct
    )
    {
        var startPoint = baseBranch;
        var remote = await TryGitAsync(
            repoPath,
            ct,
            "rev-parse",
            "--verify",
            "--quiet",
            $"refs/remotes/origin/{baseBranch}^{{commit}}"
        );
        if (remote.Ok)
            startPoint = $"origin/{baseBranch}";

        var resolved = await TryGitAsync(
            repoPath,
            ct,
            "rev-parse",
            "--verify",
            startPoint + "^{commit}"
        );
        if (!resolved.Ok && Regex.IsMatch(baseBranch, "^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$"))
        {
            await GitAsync(repoPath, ct, "fetch", "--no-tags", "origin", baseBranch);
            resolved = await TryGitAsync(
                repoPath,
                ct,
                "rev-parse",
                "--verify",
                baseBranch + "^{commit}"
            );
        }
        if (!resolved.Ok)
            throw new WorkspaceException(
                "Requested base commit is unavailable; increase clone depth or use Full."
            );
        return resolved.StdOut.Trim();
    }

    // Nhánh còn sót từ lần chạy bị bỏ dở (chưa kịp ghi AgentRun nên tên nhánh không đổi): xoá bản cục bộ để tạo lại.
    private async Task DeleteLeftoverBranchAsync(
        string branchName,
        string repoPath,
        CancellationToken ct
    )
    {
        var leftover = await TryGitAsync(
            repoPath,
            ct,
            "rev-parse",
            "--verify",
            "--quiet",
            $"refs/heads/{branchName}"
        );
        if (leftover.Ok)
            await TryGitAsync(repoPath, ct, "branch", "-D", branchName);
    }

    public async Task CleanupAsync(AppWorkspace workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        FileLock? acquired = null;
        var root = Path.GetFullPath(_options.RootPath);
        await using var prepare = await FileLock.AcquireAsync(
            WorkspaceFiles.LockPath(root, workspace.Path, "prepare"),
            TimeSpan.FromSeconds(_options.GitTimeoutSeconds),
            cancellationToken
        );
        if (workspace.Lifetime is FileLock owned && !owned.IsHeld)
            return;
        if (workspace.Lifetime == null)
            acquired =
                WorkspaceFiles.TryLock(WorkspaceFiles.LockPath(root, workspace.Path, "use"))
                ?? throw new WorkspaceException("Workspace is in use.");
        try
        {
            await CleanupCoreAsync(workspace, cancellationToken);
        }
        finally
        {
            if (workspace.Lifetime != null)
                await workspace.Lifetime.DisposeAsync();
            if (acquired != null)
                await acquired.DisposeAsync();
        }
    }

    private async Task CleanupCoreAsync(AppWorkspace workspace, CancellationToken ct)
    {
        var root = Path.GetFullPath(_options.RootPath);
        var run = EnsureInside(root, workspace.Path);
        var repo = EnsureInside(root, workspace.RepoPath);
        WorkspaceFiles.Safe(root, Path.Combine(repo, ".git"));
        if (
            !run.StartsWith(
                Path.Combine(root, "runs") + Path.DirectorySeparatorChar,
                WorkspaceFiles.Comparison
            )
            || !repo.StartsWith(
                Path.Combine(root, "repos") + Path.DirectorySeparatorChar,
                WorkspaceFiles.Comparison
            )
        )
            throw new WorkspaceException("Invalid workspace run/repo directory.");
        await using var repoLock = await FileLock.AcquireAsync(
            WorkspaceFiles.LockPath(root, repo, "repo"),
            TimeSpan.FromSeconds(_options.GitTimeoutSeconds),
            ct
        );
        if (Directory.Exists(Path.Combine(repo, ".git")))
        {
            if (Directory.Exists(run))
                await TryGitAsync(repo, ct, "worktree", "remove", "--force", run);
            await TryGitAsync(repo, ct, "worktree", "prune", "--expire=now");
        }
        if (Directory.Exists(run))
            DeleteDirectory(run);
        if (Directory.Exists(Path.Combine(repo, ".git")))
            await TryGitAsync(repo, ct, "worktree", "prune", "--expire=now");
        File.Delete(WorkspaceFiles.Marker(root, run, "owner"));
    }

    private async Task ApplyProfileAsync(
        string root,
        string repo,
        string run,
        RepoProfile profile,
        CancellationToken ct
    )
    {
        if (profile.Submodules == "recursive" && File.Exists(Path.Combine(run, ".gitmodules")))
        {
            // A separate lock covers optional module metadata, without holding the fetch/worktree lock.
            await using var moduleLock = await FileLock.AcquireAsync(
                WorkspaceFiles.LockPath(root, repo, "modules"),
                TimeSpan.FromSeconds(_options.GitTimeoutSeconds),
                ct
            );
            await GitAsync(run, ct, "submodule", "update", "--init", "--recursive");
        }

        var scan = await ScanRepositoryPolicyAsync(run, ct);
        if (!scan.HasLfs)
            return;
        await FetchLfsAsync(run, profile, scan.GitRoots, ct);
    }

    private sealed record PolicyScan(bool HasLfs, HashSet<string> GitRoots);

    // Smudge is always disabled for checkout; inspect root and nested attribute files before any LFS download.
    private static async Task<PolicyScan> ScanRepositoryPolicyAsync(
        string run,
        CancellationToken ct
    )
    {
        var dirs = new Stack<string>();
        dirs.Push(run);
        var files = 0;
        var hasLfs = false;
        var gitRoots = new HashSet<string>(StringComparer.Ordinal) { run };
        while (dirs.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var entry in Directory.EnumerateFileSystemEntries(dirs.Pop()))
            {
                if (++files > 1000000)
                    throw new WorkspaceException(
                        "Repository policy scan exceeds one million filesystem entries."
                    );
                hasLfs |= await ScanEntryAsync(entry, dirs, gitRoots, ct);
            }
        }
        return new PolicyScan(hasLfs, gitRoots);
    }

    /// <summary>Một mục trong cây: đẩy thư mục con vào hàng đợi, ghi nhận gốc git, và trả true nếu <c>.gitattributes</c> bật LFS.</summary>
    private static async Task<bool> ScanEntryAsync(
        string entry,
        Stack<string> dirs,
        HashSet<string> gitRoots,
        CancellationToken ct
    )
    {
        if (WorkspaceFiles.IsLink(entry))
            return false;
        if (Directory.Exists(entry))
        {
            if (Path.GetFileName(entry) != ".git")
                dirs.Push(entry);
            return false;
        }
        if (Path.GetFileName(entry) == ".git")
            gitRoots.Add(Path.GetDirectoryName(entry)!);
        if (Path.GetFileName(entry) != ".gitattributes")
            return false;
        if (new FileInfo(entry).Length > 1024 * 1024)
            throw new WorkspaceException("Git attributes file exceeds the policy scan limit.");
        var text = await File.ReadAllTextAsync(entry, ct);
        return Regex.IsMatch(
            text,
            @"(?:^|\s)filter\s*=\s*lfs(?:\s|$)",
            RegexOptions.Multiline | RegexOptions.IgnoreCase
        );
    }

    private async Task FetchLfsAsync(
        string run,
        RepoProfile profile,
        HashSet<string> gitRoots,
        CancellationToken ct
    )
    {
        if (profile.Lfs == "reject")
            throw new WorkspaceException(
                "Git LFS detected; this repository profile uses Lfs=reject. Configure Lfs=fetch and install git-lfs to enable it."
            );
        if (gitRoots.Any(path => File.Exists(Path.Combine(path, ".lfsconfig"))))
            throw new WorkspaceException(
                "Repository-controlled .lfsconfig endpoints are not permitted for automatic LFS fetch."
            );
        var installed = await TryGitAsync(run, ct, "lfs", "version");
        if (!installed.Ok)
            throw new WorkspaceException("Lfs=fetch requires git-lfs on the Worker host.");
        foreach (var path in gitRoots)
            await GitAsync(path, ct, "lfs", "pull");
    }

    private string ValidateRepoUrl(string? repoUrl)
    {
        if (string.IsNullOrWhiteSpace(repoUrl))
            throw new WorkspaceException("RepoUrl is required to provision a workspace.");
        repoUrl = repoUrl.Trim();
        if (repoUrl.StartsWith('-') || !Uri.TryCreate(repoUrl, UriKind.Absolute, out var uri))
            throw new WorkspaceException("RepoUrl is not a valid absolute URL.");

        var scheme = uri.Scheme.ToLowerInvariant();
        var allowed =
            scheme == "file"
                ? _options.AllowFileRepos
                : _options.AllowedRepoSchemes.Any(s =>
                    string.Equals(s, scheme, StringComparison.OrdinalIgnoreCase)
                );
        if (!allowed)
            throw new WorkspaceException($"RepoUrl scheme '{scheme}' is not allowed.");
        return repoUrl;
    }

    private static readonly Regex NamespaceRegex = new(
        @"^[A-Za-z0-9-]{1,64}$",
        RegexOptions.Compiled
    );

    private static string? ValidateNamespace(string? ns)
    {
        if (string.IsNullOrWhiteSpace(ns))
            return null;
        if (!NamespaceRegex.IsMatch(ns))
            throw new WorkspaceException($"Invalid workspace namespace '{ns}'.");
        return ns;
    }

    private static void ValidateBranchName(string? branch)
    {
        if (
            string.IsNullOrEmpty(branch)
            || !BranchNameRegex.IsMatch(branch)
            || branch.Contains("..")
            || branch.EndsWith('/')
            || branch.EndsWith(".lock")
            || branch.Contains("//")
        )
            throw new WorkspaceException($"Invalid branch name '{branch}'.");
    }

    private static void ValidateBaseBranch(string? branch)
    {
        if (
            string.IsNullOrEmpty(branch)
            || !BaseBranchRegex.IsMatch(branch)
            || branch.Contains("..")
            || branch.StartsWith('-')
            || branch.StartsWith('/')
            || branch.EndsWith('/')
        )
            throw new WorkspaceException($"Invalid base branch '{branch}'.");
    }

    private static string Hash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes, 0, 8).ToLowerInvariant();
    }

    private static string EnsureInside(string root, string path) => WorkspaceFiles.Safe(root, path);

    private static async Task ExcludeAiRunAsync(string repoPath, CancellationToken ct)
    {
        var infoDir = Path.Combine(repoPath, ".git", "info");
        Directory.CreateDirectory(infoDir);
        var file = Path.Combine(infoDir, "exclude");
        var existing = File.Exists(file) ? await File.ReadAllTextAsync(file, ct) : string.Empty;
        if (existing.Split('\n').Any(l => l.Trim() == ".ai-run/"))
            return;
        var prefix = existing.Length > 0 && !existing.EndsWith('\n') ? "\n" : string.Empty;
        await File.AppendAllTextAsync(file, prefix + ".ai-run/\n", ct);
    }

    internal static void DeleteDirectory(string path) => WorkspaceFiles.Delete(path);

    private Task<GitResult> TryGitAsync(string cwd, CancellationToken ct, params string[] args)
    {
        var hooks = WorkspaceFiles.Safe(
            Path.GetFullPath(_options.RootPath),
            Path.Combine(Path.GetFullPath(_options.RootPath), ".disabled-hooks")
        );
        Directory.CreateDirectory(hooks);
        var safeArgs = new List<string>
        {
            "-c",
            "core.hooksPath=" + hooks,
            "-c",
            "protocol.ext.allow=never",
            "-c",
            "protocol.file.allow=" + (_options.AllowFileRepos ? "always" : "never"),
        };
        safeArgs.AddRange(
            new[]
            {
                "-c",
                "protocol.allow=never",
                "-c",
                "protocol.https.allow=always",
                "-c",
                "protocol.ssh.allow=always",
                "-c",
                "fetch.recurseSubmodules=false",
                "-c",
                "submodule.recurse=false",
            }
        );
        // Do not invoke a globally installed/broken LFS driver before the explicit repository policy check.
        safeArgs.AddRange(
            new[]
            {
                "-c",
                "filter.lfs.process=",
                "-c",
                "filter.lfs.smudge=",
                "-c",
                "filter.lfs.required=false",
            }
        );
        safeArgs.AddRange(args);
        return GitRunner.RunAsync(
            _options.GitExecutable,
            cwd,
            safeArgs,
            ct,
            _options.GitTimeoutSeconds,
            new Dictionary<string, string> { ["GIT_LFS_SKIP_SMUDGE"] = "1" }
        );
    }

    private async Task<GitResult> GitAsync(string cwd, CancellationToken ct, params string[] args)
    {
        var r = await TryGitAsync(cwd, ct, args);
        if (!r.Ok)
            throw new WorkspaceException(
                $"git {args[0]} failed (exit {r.ExitCode}); check repository access and clone settings."
            );
        return r;
    }
}
