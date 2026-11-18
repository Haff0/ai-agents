using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Indexing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Indexing;

/// <summary>
/// Chạy một job lập chỉ mục (Worker): dựng worktree của nhánh, quyết định đầy đủ/tăng dần theo <c>lastIndexedCommit</c>,
/// gọi <see cref="IIndexer"/>, ghi tiến độ và kết quả vào bản ghi job, rồi cập nhật trạng thái chỉ mục.
/// Lỗi nghiệp vụ (repo không clone được, Qdrant/embedding lỗi) chốt job Failed kèm lý do và KHÔNG ném: message được ack,
/// người dùng gọi lại API khi đã sửa nguyên nhân. Chỉ huỷ (tắt Worker) mới ném, sau khi trả job về Queued.
/// </summary>
public sealed class IndexJobRunner
{
    private const int MaxErrorChars = 1000;

    private readonly IIndexJobRepository _jobs;
    private readonly IWorkspaceProvisioner _workspaces;
    private readonly IIndexer _indexer;
    private readonly IIndexEnvironment _environment;
    private readonly IndexingOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<IndexJobRunner> _logger;

    public IndexJobRunner(
        IIndexJobRepository jobs,
        IWorkspaceProvisioner workspaces,
        IIndexer indexer,
        IIndexEnvironment environment,
        IOptions<IndexingOptions> options,
        ILogger<IndexJobRunner> logger,
        TimeProvider? time = null
    )
    {
        _jobs = jobs;
        _workspaces = workspaces;
        _indexer = indexer;
        _environment = environment;
        _options = options.Value;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <returns>Job sau khi chạy; null nếu không tìm thấy (khác tenant hoặc đã bị xoá).</returns>
    public async Task<CodeIndexJob?> RunAsync(Guid jobId, CancellationToken ct)
    {
        var job = await _jobs.GetAsync(jobId, ct);
        if (job is null)
        {
            _logger.LogWarning("Index job {JobId} không tồn tại; bỏ qua.", jobId);
            return null;
        }

        // Thông điệp giao lại: job đã xong thì không chạy lại; job đang chạy bởi Worker khác (còn "sống") thì để yên.
        if (job.Status is CodeIndexJobStatus.Completed or CodeIndexJobStatus.Failed)
            return job;
        if (job.Status == CodeIndexJobStatus.Running && IsFresh(job))
            return job;

        if (_environment.UnavailableReason is { } reason)
        {
            job.Fail(reason);
            await _jobs.UpdateAsync(job, CancellationToken.None);
            return job;
        }

        job.MarkRunning();
        await _jobs.UpdateAsync(job, ct);
        return await RunClaimedAsync(job, ct);
    }

    private async Task<CodeIndexJob> RunClaimedAsync(CodeIndexJob job, CancellationToken ct)
    {
        Workspace? workspace = null;
        try
        {
            workspace = await _workspaces.ProvisionAsync(
                new WorkspaceRequest(
                    job.Id,
                    job.RepoUrl,
                    job.Branch,
                    $"ai/index/{job.Id:N}",
                    TenantNamespaces.WorkspaceSegment(job.TenantId, job.ProjectId)
                ),
                ct
            );
            return await IndexWorkspaceAsync(job, workspace, ct);
        }
        catch (OperationCanceledException)
        {
            await RequeueQuietlyAsync(job);
            throw;
        }
        catch (Exception ex)
        {
            var message = SecretRedactor.Truncate(SecretRedactor.Redact(ex.Message), MaxErrorChars);
            _logger.LogWarning(ex, "Index job {JobId} thất bại: {Message}", job.Id, message);
            job.Fail(message);
            await _jobs.UpdateAsync(job, CancellationToken.None);
            return job;
        }
        finally
        {
            if (workspace is not null)
                await CleanupWorkspaceAsync(workspace, job);
        }
    }

    private async Task<CodeIndexJob> IndexWorkspaceAsync(
        CodeIndexJob job,
        Workspace workspace,
        CancellationToken ct
    )
    {
        var state = await _jobs.GetStateAsync(job.ProjectId, job.RepoKey, job.Branch, ct);
        var from = job.FullRequested ? null : state?.LastIndexedCommit;
        var to = workspace.BaseCommit;

        if (from is not null && string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            // Không có gì mới kể từ lần lập chỉ mục trước.
            job.Complete(new IndexStats(), from, to, ranFull: false, durationMs: 0);
            await _jobs.UpdateAsync(job, CancellationToken.None);
            _logger.LogInformation(
                "Index job {JobId}: chỉ mục đã ở commit {Commit}; không có gì để làm.",
                job.Id,
                to
            );
            return job;
        }

        var result = await _indexer.IndexAsync(
            new IndexJob(job.RepoUrl, job.Branch, from, to),
            new IndexTarget(job.TenantId, job.ProjectId, workspace.Path),
            new JobProgress(_jobs, job),
            ct
        );

        await RecordStateAsync(job, state, to, result.Stats.ChunksUpserted, CancellationToken.None);
        job.Complete(
            result.Stats,
            result.FromCommit,
            result.ToCommit,
            result.Full,
            result.DurationMs
        );
        await _jobs.UpdateAsync(job, CancellationToken.None);
        return job;
    }

    // Worker đang tắt: trả job về hàng đợi để Worker khác chạy lại từ đầu (chạy lại rẻ vì chunk không đổi được bỏ qua).
    private async Task RequeueQuietlyAsync(CodeIndexJob job)
    {
        job.Requeue();
        try
        {
            await _jobs.UpdateAsync(job, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không trả được index job {JobId} về Queued.", job.Id);
        }
    }

    private async Task CleanupWorkspaceAsync(Workspace workspace, CodeIndexJob job)
    {
        try
        {
            await _workspaces.CleanupAsync(workspace, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không dọn được workspace của index job {JobId}.", job.Id);
        }
    }

    private bool IsFresh(CodeIndexJob job) =>
        job.UpdatedUtc
        > _time.GetUtcNow().UtcDateTime
            - TimeSpan.FromMinutes(Math.Max(1, _options.StaleJobMinutes));

    private async Task RecordStateAsync(
        CodeIndexJob job,
        CodeIndexState? state,
        string commit,
        int chunksUpserted,
        CancellationToken ct
    )
    {
        if (state is null)
        {
            state = CodeIndexState.Create(
                job.TenantId,
                job.ProjectId,
                job.RepoUrl,
                job.RepoKey,
                job.Branch,
                job.Collection,
                commit
            );
        }

        state.MarkIndexed(commit, chunksUpserted);
        await _jobs.SaveStateAsync(state, ct);
    }

    private sealed class JobProgress : IIndexProgress
    {
        private readonly IIndexJobRepository _jobs;
        private readonly CodeIndexJob _job;

        public JobProgress(IIndexJobRepository jobs, CodeIndexJob job)
        {
            _jobs = jobs;
            _job = job;
        }

        public async Task ReportAsync(IndexStats snapshot, CancellationToken ct)
        {
            _job.ReportProgress(snapshot);
            await _jobs.UpdateAsync(_job, ct);
        }
    }
}
