using Hrm.Application.Abstractions.Workspace;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Workspace;

public sealed record WorkspaceSweepResult(
    int Scanned,
    int Removed,
    int SkippedFresh,
    int SkippedActive,
    int Failed
)
{
    public static readonly WorkspaceSweepResult Empty = new(0, 0, 0, 0, 0);
}

/// <summary>
/// Dọn các thư mục <c>runs/&lt;workRequestId&gt;</c> bị bỏ lại (Worker crash, cleanup lỗi) nằm trên volume workspace.
/// Chỉ đụng tới thư mục con trực tiếp của <c>runs/</c> có tên là GUID dạng "N" (đúng định dạng do
/// <see cref="GitWorkspaceProvisioner"/> tạo). Bỏ qua thư mục còn mới (theo <see cref="WorkspaceOptions.RetentionHours"/>)
/// và thư mục của WorkRequest đang chạy do <c>isActive</c> báo; lỗi khi hỏi trạng thái được coi là "đang chạy" cho an toàn.
/// Cache repo (<c>repos/</c>) được giữ để lần sau clone nhanh.
/// </summary>
public sealed class WorkspaceSweeper
{
    private readonly WorkspaceOptions _options;
    private readonly ILogger<WorkspaceSweeper> _logger;

    public WorkspaceSweeper(IOptions<WorkspaceOptions> options, ILogger<WorkspaceSweeper> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<WorkspaceSweepResult> SweepAsync(
        Func<Guid, CancellationToken, Task<bool>> isActive,
        CancellationToken ct,
        DateTime? utcNow = null,
        TimeSpan? grace = null
    )
    {
        ArgumentNullException.ThrowIfNull(isActive);
        if (grace == null && _options.RetentionHours <= 0)
            return WorkspaceSweepResult.Empty;

        var root = Path.GetFullPath(_options.RootPath);
        var runsDir = Path.Combine(root, "runs");
        WorkspaceFiles.Safe(root, runsDir);
        if (!Directory.Exists(runsDir))
            return WorkspaceSweepResult.Empty;

        var cutoff =
            (utcNow ?? DateTime.UtcNow) - (grace ?? TimeSpan.FromHours(_options.RetentionHours));
        int scanned = 0,
            removed = 0,
            fresh = 0,
            active = 0,
            failed = 0;

        foreach (var dir in WorkspaceFiles.Entries(runsDir, runs: true))
        {
            ct.ThrowIfCancellationRequested();

            var outcome = await SweepOneAsync(new RunDir(root, dir), cutoff, isActive, ct)
                .ConfigureAwait(false);
            if (outcome == SweepOutcome.Ignored)
                continue; // không phải thư mục do provisioner tạo: không đụng tới

            scanned++;
            switch (outcome)
            {
                case SweepOutcome.Removed:
                    removed++;
                    break;
                case SweepOutcome.Fresh:
                    fresh++;
                    break;
                case SweepOutcome.Active:
                    active++;
                    break;
                case SweepOutcome.Failed:
                    failed++;
                    break;
            }
        }

        if (removed > 0)
            await PruneWorktreeMetadataAsync(root, ct).ConfigureAwait(false);

        return new WorkspaceSweepResult(scanned, removed, fresh, active, failed);
    }

    private enum SweepOutcome
    {
        Ignored,
        Skipped,
        Active,
        Fresh,
        Removed,
        Failed,
    }

    /// <summary>Gốc workspace và thư mục của một run bên trong nó.</summary>
    private readonly record struct RunDir(string Root, string Dir);

    private async Task<SweepOutcome> SweepOneAsync(
        RunDir run,
        DateTime cutoff,
        Func<Guid, CancellationToken, Task<bool>> isActive,
        CancellationToken ct
    )
    {
        var (root, dir) = run;
        if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out var workRequestId))
            return SweepOutcome.Ignored;

        if (IsLink(dir))
        {
            // Không bao giờ đi theo symlink/junction: chỉ xóa được thứ nằm thật sự trong runs/.
            _logger.LogWarning("Bỏ qua {Dir}: là symlink/junction", dir);
            return SweepOutcome.Skipped;
        }

        WorkspaceFiles.Safe(root, dir);
        await using var runLock = WorkspaceFiles.TryLock(WorkspaceFiles.LockPath(root, dir, "use"));
        if (runLock == null)
            return SweepOutcome.Active;

        if (LastActivityUtc(dir) > cutoff)
            return SweepOutcome.Fresh;

        if (await IsOwnerActiveAsync(run, workRequestId, isActive, ct).ConfigureAwait(false))
            return SweepOutcome.Active;
        return RemoveRun(root, dir, workRequestId) ? SweepOutcome.Removed : SweepOutcome.Failed;
    }

    /// <summary>WorkRequest chủ còn hoạt động; không xác định được thì coi là còn hoạt động để giữ lại workspace.</summary>
    private async Task<bool> IsOwnerActiveAsync(
        RunDir run,
        Guid workRequestId,
        Func<Guid, CancellationToken, Task<bool>> isActive,
        CancellationToken ct
    )
    {
        var (root, dir) = run;
        try
        {
            return await isActive(WorkspaceFiles.Owner(root, dir, workRequestId), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Không xác định được trạng thái WorkRequest {Id}; giữ lại workspace",
                workRequestId
            );
            return true;
        }
    }

    private bool RemoveRun(string root, string dir, Guid workRequestId)
    {
        try
        {
            GitWorkspaceProvisioner.DeleteDirectory(dir);
            File.Delete(WorkspaceFiles.Marker(root, dir, "owner"));
            WorkspaceMetrics.Reclaimed.Add(1);
            _logger.LogInformation("Đã dọn workspace quá hạn của WorkRequest {Id}", workRequestId);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Không xóa được workspace {Dir}", dir);
            return false;
        }
    }

    /// <summary>Mốc ghi gần nhất của thư mục run hoặc của các mục con trực tiếp (worktree đang được AI sửa thì mới).</summary>
    private static DateTime LastActivityUtc(string dir)
    {
        var latest = Directory.GetLastWriteTimeUtc(dir);
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
            {
                if (WorkspaceFiles.IsLink(entry))
                    continue;
                var t = File.GetLastWriteTimeUtc(entry);
                if (t > latest)
                    latest = t;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Không đọc được nội dung: dùng mốc của chính thư mục.
        }

        return latest;
    }

    private static bool IsLink(string dir) =>
        new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>Xóa thư mục run làm repo cache còn metadata worktree mồ côi; prune để <c>git worktree list</c> sạch.</summary>
    private async Task PruneWorktreeMetadataAsync(string root, CancellationToken ct)
    {
        var reposDir = Path.Combine(root, "repos");
        if (!Directory.Exists(reposDir))
            return;

        foreach (var repo in WorkspaceFiles.Entries(reposDir, runs: false))
        {
            if (!Directory.Exists(Path.Combine(repo, ".git")))
                continue;

            try
            {
                WorkspaceFiles.Safe(root, Path.Combine(repo, ".git"));
                await using var repoLock = WorkspaceFiles.TryLock(
                    WorkspaceFiles.LockPath(root, repo, "repo")
                );
                if (repoLock == null)
                    continue;
                var result = await GitRunner
                    .RunAsync(
                        _options.GitExecutable,
                        repo,
                        new[] { "worktree", "prune", "--expire=now" },
                        ct,
                        _options.GitTimeoutSeconds
                    )
                    .ConfigureAwait(false);
                if (!result.Ok)
                    _logger.LogWarning(
                        "git worktree prune thất bại trong {Repo}: {Error}",
                        repo,
                        result.StdErr.Trim()
                    );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Không chạy được git worktree prune trong {Repo}", repo);
            }
        }
    }
}

/// <summary>
/// Kiểm tra thư mục gốc workspace ghi được (volume gắn sai chủ sở hữu khiến user non-root không ghi được).
/// Không bao giờ ném: trả về lỗi dạng chuỗi để Worker log rõ ràng.
/// </summary>
public static class WorkspaceRootProbe
{
    public static (bool Ok, string? Error) Verify(string rootPath)
    {
        try
        {
            var root = Path.GetFullPath(rootPath);
            Directory.CreateDirectory(Path.Combine(root, "runs"));
            Directory.CreateDirectory(Path.Combine(root, "repos"));

            var probe = Path.Combine(root, $".write-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return (true, null);
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            return (false, $"Thư mục workspace '{rootPath}' không ghi được: {ex.Message}");
        }
    }
}
