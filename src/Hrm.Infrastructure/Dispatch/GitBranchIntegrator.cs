using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Dispatch;

/// <summary>
/// Hợp nhất nhánh package vào <c>integration/&lt;plan&gt;</c> trong một worktree riêng (<c>&lt;root&gt;/integrations/...</c>) của repo cache.
/// Chỉ ghi vào nhánh tích hợp: không bao giờ chạm nhánh gốc (<c>main</c>) và không đẩy lên remote (plan 003: chỉ người merge vào main).
/// Xung đột ⇒ <c>merge --abort</c>, nhánh tích hợp giữ nguyên; build/test chạy qua <see cref="IIntegrationVerifier"/> (sandbox).
/// </summary>
public sealed class GitBranchIntegrator : IBranchIntegrator
{
    private static readonly Regex PlanRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex PackageBranchRegex = new(
        @"^ai/[A-Za-z0-9._/-]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex BaseBranchRegex = new(
        @"^[A-Za-z0-9._/-]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RepoGates = new(
        StringComparer.OrdinalIgnoreCase
    );

    private readonly WorkspaceOptions _workspace;
    private readonly DispatchOptions _dispatch;
    private readonly IIntegrationVerifier _verifier;
    private readonly ILogger<GitBranchIntegrator> _logger;
    private readonly TimeProvider _time;

    public GitBranchIntegrator(
        IOptions<WorkspaceOptions> workspace,
        IOptions<DispatchOptions> dispatch,
        IIntegrationVerifier verifier,
        ILogger<GitBranchIntegrator> logger,
        TimeProvider? time = null
    )
    {
        _workspace = workspace.Value;
        _dispatch = dispatch.Value;
        _verifier = verifier;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public static string IntegrationBranchName(string planId) => $"integration/{planId}";

    public async Task PrepareAsync(
        string planId,
        string repoPath,
        string baseBranch,
        CancellationToken ct
    )
    {
        var repo = ResolveRepo(planId, repoPath, baseBranch);
        await using var _ = await LockAsync(repo, ct).ConfigureAwait(false);
        var integration = IntegrationBranchName(planId);

        // Worktree cũ (nếu có) giữ nhánh đang checkout nên phải gỡ trước khi đổi tên nhánh.
        await RemoveWorktreeAsync(repo, planId, ct).ConfigureAwait(false);
        await BackupPreviousIntegrationBranchAsync(repo, integration, ct).ConfigureAwait(false);
        await CreateBranchAsync(repo, integration, baseBranch, ct).ConfigureAwait(false);
    }

    private async Task BackupPreviousIntegrationBranchAsync(
        RepoContext repo,
        string integration,
        CancellationToken ct
    )
    {
        var existing = await TryAsync(
                repo.RepoPath,
                ct,
                "rev-parse",
                "--verify",
                "--quiet",
                $"refs/heads/{integration}"
            )
            .ConfigureAwait(false);
        if (!existing.Ok)
            return;

        var backup =
            $"{integration}-prev-{_time.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}";
        await GitAsync(repo.RepoPath, ct, "branch", "-m", integration, backup)
            .ConfigureAwait(false);
        _logger.LogInformation(
            "Nhánh tích hợp cũ {Old} được giữ lại thành {Backup}",
            integration,
            backup
        );
    }

    public async Task<MergeOutcome> MergeAsync(
        string planId,
        string repoPath,
        string baseBranch,
        IntegrationBranch branch,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(branch);
        var repo = ResolveRepo(planId, repoPath, baseBranch);
        ValidatePackageBranch(branch.Branch);

        var integration = IntegrationBranchName(planId);
        await using var _ = await LockAsync(repo, ct).ConfigureAwait(false);
        var worktree = await EnsureWorktreeAsync(repo, planId, baseBranch, ct)
            .ConfigureAwait(false);

        if (!await BranchExistsAsync(repo, branch.Branch, ct).ConfigureAwait(false))
            return new MergeOutcome(
                false,
                integration,
                Array.Empty<string>(),
                $"Nhánh '{branch.Branch}' không tồn tại trong repo."
            );

        var attempt = new MergeAttempt(worktree, planId, integration, branch);
        var merge = await TryMergeAsync(attempt, ct).ConfigureAwait(false);
        if (merge.Ok)
        {
            _logger.LogInformation(
                "Đã hợp nhất {Branch} vào {Integration}",
                branch.Branch,
                integration
            );
            return new MergeOutcome(true, integration, Array.Empty<string>(), null);
        }

        return await AbortConflictedMergeAsync(attempt, merge, ct).ConfigureAwait(false);
    }

    private async Task<bool> BranchExistsAsync(
        RepoContext repo,
        string branch,
        CancellationToken ct
    )
    {
        var exists = await TryAsync(
                repo.RepoPath,
                ct,
                "rev-parse",
                "--verify",
                "--quiet",
                $"refs/heads/{branch}^{{commit}}"
            )
            .ConfigureAwait(false);
        return exists.Ok;
    }

    private static void ValidatePackageBranch(string branch)
    {
        if (
            !PackageBranchRegex.IsMatch(branch)
            || branch.Contains("..")
            || branch.EndsWith(".lock", StringComparison.Ordinal)
        )
            throw new WorkspaceException($"Tên nhánh package không hợp lệ: '{branch}'.");
    }

    /// <summary>Một lần hợp nhất nhánh package vào worktree tích hợp.</summary>
    private sealed record MergeAttempt(
        string Worktree,
        string PlanId,
        string Integration,
        IntegrationBranch Branch
    );

    private Task<GitResult> TryMergeAsync(MergeAttempt attempt, CancellationToken ct) =>
        TryAsync(
            attempt.Worktree,
            ct,
            "-c",
            $"user.name={_dispatch.GitUserName}",
            "-c",
            $"user.email={_dispatch.GitUserEmail}",
            "-c",
            "commit.gpgsign=false",
            "merge",
            "--no-ff",
            "--no-verify",
            "-m",
            $"merge(plan-{attempt.PlanId}): {attempt.Branch.PackageId} ({attempt.Branch.Branch})",
            attempt.Branch.Branch
        );

    private async Task<MergeOutcome> AbortConflictedMergeAsync(
        MergeAttempt attempt,
        GitResult merge,
        CancellationToken ct
    )
    {
        var worktree = attempt.Worktree;
        var unmerged = await TryAsync(worktree, ct, "diff", "--name-only", "--diff-filter=U", "-z")
            .ConfigureAwait(false);
        var files = unmerged.Ok
            ? unmerged
                .StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(f => f.Trim())
                .ToList()
            : new List<string>();

        // Luôn trả nhánh tích hợp về trạng thái sạch trước khi báo lỗi.
        await TryAsync(worktree, CancellationToken.None, "merge", "--abort").ConfigureAwait(false);
        await TryAsync(worktree, CancellationToken.None, "reset", "--hard", "HEAD")
            .ConfigureAwait(false);

        var detail = files.Count > 0 ? null : (merge.StdErr + " " + merge.StdOut).Trim();
        _logger.LogWarning(
            "Hợp nhất {Branch} vào {Integration} thất bại ({Count} file xung đột)",
            attempt.Branch.Branch,
            attempt.Integration,
            files.Count
        );
        return new MergeOutcome(false, attempt.Integration, files, detail);
    }

    public async Task<IntegrationVerification> VerifyAsync(
        string planId,
        string repoPath,
        CancellationToken ct
    )
    {
        // Không giữ khoá repo: build/test có thể chạy rất lâu và worktree tích hợp chỉ thuộc về lần điều phối này.
        var repo = ResolveRepo(planId, repoPath, "main");
        var worktree = WorktreePath(repo, planId);
        if (!Directory.Exists(worktree))
            return new IntegrationVerification(
                false,
                "Chưa có worktree của nhánh tích hợp (chưa hợp nhất package nào)."
            );

        var timeout = TimeSpan.FromMinutes(Math.Max(1, _dispatch.VerifyTimeoutMinutes));
        return await _verifier
            .VerifyAsync(worktree, _dispatch.EffectiveVerifyCommands, timeout, ct)
            .ConfigureAwait(false);
    }

    public async Task ReleaseAsync(string planId, string repoPath, CancellationToken ct)
    {
        var repo = ResolveRepo(planId, repoPath, "main");
        await using var _ = await LockAsync(repo, ct).ConfigureAwait(false);
        await RemoveWorktreeAsync(repo, planId, ct).ConfigureAwait(false);
    }

    public async Task<IntegrationReport> IntegrateAsync(
        string planId,
        string repoPath,
        string baseBranch,
        IReadOnlyList<IntegrationBranch> orderedBranches,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(orderedBranches);
        await PrepareAsync(planId, repoPath, baseBranch, ct).ConfigureAwait(false);

        var merged = new List<string>();
        var conflicts = new List<string>();
        foreach (var branch in orderedBranches)
        {
            var outcome = await MergeAsync(planId, repoPath, baseBranch, branch, ct)
                .ConfigureAwait(false);
            (outcome.Merged ? merged : conflicts).Add(branch.PackageId);
        }

        var buildPassed = false;
        string? tail = null;
        try
        {
            if (merged.Count > 0)
            {
                var verification = await VerifyAsync(planId, repoPath, ct).ConfigureAwait(false);
                buildPassed = verification.Passed;
                tail = verification.LogTail;
            }
        }
        finally
        {
            await ReleaseAsync(planId, repoPath, CancellationToken.None).ConfigureAwait(false);
        }

        return new IntegrationReport(
            IntegrationBranchName(planId),
            merged,
            conflicts,
            buildPassed,
            tail
        );
    }

    // ---- nội bộ ----

    private sealed record RepoContext(string Root, string RepoPath, string Relative);

    private RepoContext ResolveRepo(string planId, string repoPath, string baseBranch)
    {
        if (!PlanRegex.IsMatch(planId ?? string.Empty) || planId!.Contains(".."))
            throw new WorkspaceException($"Plan id không hợp lệ: '{planId}'.");
        if (
            string.IsNullOrEmpty(baseBranch)
            || !BaseBranchRegex.IsMatch(baseBranch)
            || baseBranch.Contains("..")
            || baseBranch.StartsWith('-')
            || baseBranch.StartsWith('/')
            || baseBranch.EndsWith('/')
        )
            throw new WorkspaceException($"Nhánh gốc không hợp lệ: '{baseBranch}'.");

        var root = Path.GetFullPath(_workspace.RootPath);
        var repos = Path.Combine(root, "repos");
        var full = Path.GetFullPath(repoPath);
        var prefix = repos + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new WorkspaceException("Repo không nằm trong thư mục repos của workspace.");

        return new RepoContext(root, full, Path.GetRelativePath(repos, full));
    }

    private static string WorktreePath(RepoContext repo, string planId) =>
        Path.Combine(repo.Root, "integrations", repo.Relative, planId);

    private async Task<IAsyncDisposable> LockAsync(RepoContext repo, CancellationToken ct)
    {
        // Trong process: tuần tự hoá mọi thao tác tích hợp trên cùng repo; giữa process: dùng chung khoá file với provisioner.
        var gate = RepoGates.GetOrAdd(repo.RepoPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = await FileLock
                .AcquireAsync(
                    repo.RepoPath + ".lock",
                    TimeSpan.FromSeconds(Math.Max(30, _workspace.GitTimeoutSeconds)),
                    ct
                )
                .ConfigureAwait(false);
            return new Releaser(gate, file);
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    private sealed class Releaser : IAsyncDisposable
    {
        private readonly SemaphoreSlim _gate;
        private readonly IAsyncDisposable _file;

        public Releaser(SemaphoreSlim gate, IAsyncDisposable file)
        {
            _gate = gate;
            _file = file;
        }

        public async ValueTask DisposeAsync()
        {
            await _file.DisposeAsync().ConfigureAwait(false);
            _gate.Release();
        }
    }

    private async Task CreateBranchAsync(
        RepoContext repo,
        string integration,
        string baseBranch,
        CancellationToken ct
    )
    {
        var start = baseBranch;
        var remote = await TryAsync(
                repo.RepoPath,
                ct,
                "rev-parse",
                "--verify",
                "--quiet",
                $"refs/remotes/origin/{baseBranch}^{{commit}}"
            )
            .ConfigureAwait(false);
        if (remote.Ok)
            start = $"origin/{baseBranch}";

        var resolved = await TryAsync(
                repo.RepoPath,
                ct,
                "rev-parse",
                "--verify",
                "--quiet",
                $"{start}^{{commit}}"
            )
            .ConfigureAwait(false);
        if (!resolved.Ok)
            throw new WorkspaceException(
                $"Nhánh gốc '{baseBranch}' không tồn tại trong repo cache."
            );

        await GitAsync(repo.RepoPath, ct, "branch", "--no-track", integration, start)
            .ConfigureAwait(false);
    }

    private async Task<string> EnsureWorktreeAsync(
        RepoContext repo,
        string planId,
        string baseBranch,
        CancellationToken ct
    )
    {
        var integration = IntegrationBranchName(planId);
        var branch = await TryAsync(
                repo.RepoPath,
                ct,
                "rev-parse",
                "--verify",
                "--quiet",
                $"refs/heads/{integration}"
            )
            .ConfigureAwait(false);
        if (!branch.Ok)
            await CreateBranchAsync(repo, integration, baseBranch, ct).ConfigureAwait(false);

        var worktree = WorktreePath(repo, planId);
        if (File.Exists(Path.Combine(worktree, ".git")))
            return worktree;

        if (Directory.Exists(worktree))
            GitWorkspaceProvisioner.DeleteDirectory(worktree);
        Directory.CreateDirectory(Path.GetDirectoryName(worktree)!);
        await TryAsync(repo.RepoPath, ct, "worktree", "prune").ConfigureAwait(false);
        await GitAsync(repo.RepoPath, ct, "worktree", "add", worktree, integration)
            .ConfigureAwait(false);
        return worktree;
    }

    private async Task RemoveWorktreeAsync(RepoContext repo, string planId, CancellationToken ct)
    {
        var worktree = WorktreePath(repo, planId);
        if (Directory.Exists(repo.RepoPath) && Directory.Exists(worktree))
            await TryAsync(repo.RepoPath, ct, "worktree", "remove", "--force", worktree)
                .ConfigureAwait(false);
        if (Directory.Exists(worktree))
            GitWorkspaceProvisioner.DeleteDirectory(worktree);
        if (Directory.Exists(repo.RepoPath))
            await TryAsync(repo.RepoPath, ct, "worktree", "prune").ConfigureAwait(false);
    }

    private Task<GitResult> TryAsync(string cwd, CancellationToken ct, params string[] args) =>
        GitRunner.RunAsync(_workspace.GitExecutable, cwd, args, ct, _workspace.GitTimeoutSeconds);

    private async Task<GitResult> GitAsync(string cwd, CancellationToken ct, params string[] args)
    {
        var result = await TryAsync(cwd, ct, args).ConfigureAwait(false);
        if (!result.Ok)
        {
            var verb = args.First(a => !a.StartsWith('-') && !a.Contains('='));
            throw new WorkspaceException(
                $"git {verb} failed (exit {result.ExitCode}): {result.StdErr.Trim()}"
            );
        }

        return result;
    }
}
