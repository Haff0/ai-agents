using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Indexing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Indexing;

public enum RefreshOutcome
{
    /// <summary>Chỉ mục đã ở đúng commit của worktree.</summary>
    Fresh,

    /// <summary>Đã làm mới đồng bộ (chỉ phần thay đổi).</summary>
    Refreshed,

    /// <summary>Quá nhiều thay đổi để làm đồng bộ: đã xếp job nền, run này dùng chỉ mục cũ.</summary>
    Queued,

    /// <summary>Không làm mới (tắt, lỗi, hết thời gian): run dùng chỉ mục hiện có.</summary>
    Skipped,
}

/// <summary>
/// "Tự động trước run nếu chỉ mục cũ hơn HEAD" (plan 010 phase 5). Chỉ làm với repo đã từng được lập chỉ mục (chủ động
/// opt-in bằng <c>POST /api/index</c>), nên không tự đốt chi phí embedding cho repo chưa ai yêu cầu. Thay đổi nhỏ
/// (<c>AutoRefreshMaxFiles</c>) làm đồng bộ ngay trước run; thay đổi lớn đẩy sang job nền. Không bao giờ ném (trừ huỷ).
/// </summary>
public sealed class IndexRefresher
{
    private readonly IIndexer _indexer;
    private readonly IGitChangeDetector _git;
    private readonly IIndexJobRepository _jobs;
    private readonly IndexJobService _enqueue;
    private readonly IndexingOptions _options;
    private readonly ILogger<IndexRefresher> _logger;

    public IndexRefresher(
        IIndexer indexer,
        IGitChangeDetector git,
        IIndexJobRepository jobs,
        IndexJobService enqueue,
        IOptions<IndexingOptions> options,
        ILogger<IndexRefresher> logger
    )
    {
        _indexer = indexer;
        _git = git;
        _jobs = jobs;
        _enqueue = enqueue;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<RefreshOutcome> EnsureFreshAsync(
        IndexRefreshRequest request,
        CodeIndexState state,
        CancellationToken ct
    )
    {
        var (tenantId, projectId, repoUrl, branch, workTreePath, commit) = request;
        if (string.Equals(state.LastIndexedCommit, commit, StringComparison.OrdinalIgnoreCase))
            return RefreshOutcome.Fresh;

        var normalized = IndexNaming.NormalizeRepoUrl(repoUrl);
        try
        {
            string? from = state.LastIndexedCommit;
            if (!await _git.CommitExistsAsync(workTreePath, from, ct))
                from = null;

            var size = from is null
                ? (await _git.ListTreeAsync(workTreePath, commit, ct)).Count
                : (await _git.DiffAsync(workTreePath, from, commit, ct)).Count;

            if (size > _options.AutoRefreshMaxFiles)
            {
                await QueueBackgroundAsync(
                    new EnqueueIndexCommand(tenantId, projectId, normalized, branch, Full: false),
                    size,
                    ct
                );
                return RefreshOutcome.Queued;
            }

            return await RefreshNowAsync(request with { RepoUrl = normalized }, from, state, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Không làm mới được chỉ mục {Branch} trước run ({Type}); dùng chỉ mục hiện có.",
                branch,
                ex.GetType().Name
            );
            return RefreshOutcome.Skipped;
        }
    }

    private async Task QueueBackgroundAsync(
        EnqueueIndexCommand command,
        int size,
        CancellationToken ct
    )
    {
        var branch = command.Branch;
        var (job, created) = await _enqueue.EnqueueAsync(command, "auto-refresh", ct);
        _logger.LogInformation(
            "Chỉ mục {Branch} cũ ({Files} file thay đổi > {Max}): {Action} job nền {JobId}; run này dùng chỉ mục hiện có.",
            branch,
            size,
            _options.AutoRefreshMaxFiles,
            created ? "đã xếp" : "đang có",
            job.Id
        );
    }

    private async Task<RefreshOutcome> RefreshNowAsync(
        IndexRefreshRequest request,
        string? from,
        CodeIndexState state,
        CancellationToken ct
    )
    {
        var (tenantId, projectId, repoUrl, branch, workTreePath, commit) = request;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _options.AutoRefreshTimeoutSeconds)));

        // Ghi lại như một job hoàn tất để chi phí embedding của lần làm mới này cũng xem được qua API.
        var job = CodeIndexJob.Create(
            tenantId,
            projectId,
            repoUrl,
            IndexNaming.RepoKey(repoUrl),
            branch,
            IndexNaming.Collection(repoUrl, branch, tenantId, projectId),
            full: false
        );
        job.MarkRunning();
        await _jobs.AddAsync(job, ct);

        try
        {
            var result = await _indexer.IndexAsync(
                new IndexJob(repoUrl, branch, from, commit),
                new IndexTarget(tenantId, projectId, workTreePath),
                progress: null,
                timeout.Token
            );

            state.MarkIndexed(commit, result.Stats.ChunksUpserted);
            await _jobs.SaveStateAsync(state, CancellationToken.None);
            job.Complete(
                result.Stats,
                result.FromCommit,
                result.ToCommit,
                result.Full,
                result.DurationMs
            );
            await _jobs.UpdateAsync(job, CancellationToken.None);
            return RefreshOutcome.Refreshed;
        }
        catch (Exception ex)
        {
            // Hết thời gian chờ hoặc lỗi hạ tầng: ghi nhận và để run tiếp tục với chỉ mục cũ; lỗi do chính người gọi huỷ thì ném tiếp.
            var message = SecretRedactor.Truncate(SecretRedactor.Redact(ex.Message), 500);
            job.Fail(ex is OperationCanceledException ? "Auto-refresh timed out." : message);
            try
            {
                await _jobs.UpdateAsync(job, CancellationToken.None);
            }
            catch
            { /* best effort */
            }
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
                throw;
            _logger.LogWarning(
                "Làm mới chỉ mục {Branch} trước run thất bại ({Type}).",
                branch,
                ex.GetType().Name
            );
            return RefreshOutcome.Skipped;
        }
    }
}

/// <summary>Repo/nhánh/worktree/commit cần làm mới chỉ mục trước một run.</summary>
public sealed record IndexRefreshRequest(
    Guid TenantId,
    Guid ProjectId,
    string RepoUrl,
    string Branch,
    string WorkTreePath,
    string Commit
);
