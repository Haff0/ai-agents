using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Retention;

/// <summary>
/// Dọn dữ liệu quá hạn (plan 018). Ba bước, mỗi bước theo lô nhỏ, theo thứ tự an toàn:
/// <list type="number">
/// <item>Xoá nội dung <c>AgentRun</c> đã kết thúc quá <c>RunLogDays</c> (chỉ run của request ở trạng thái cuối).</item>
/// <item>Xoá nội dung <c>WorkRequest</c> ở trạng thái cuối quá <c>CompletedRequestDays</c>: đánh dấu <c>PurgedAt</c>.</item>
/// <item>Xoá cứng request đã <c>PurgedAt</c> quá <c>HardDeleteDays</c> cùng AgentRun/RoutingDecisionLog của nó.</item>
/// </list>
/// Request Queued/Running/Cancelling không bao giờ lọt vào bước nào (cả ở điều kiện truy vấn lẫn trong phương thức domain).
/// Chạy lại ngay là no-op vì các bản ghi đã xử lý không còn đủ điều kiện.
/// Một tiến trình thắng nhờ khoá tư vấn (advisory lock) của Postgres giữ trên cùng kết nối trong cả lượt; tiến trình khác bỏ qua lượt.
/// Phải chạy ở chế độ hệ thống (xuyên mọi tenant): người gọi đặt <c>ITenantContextAccessor.SetSystem()</c> trước khi gọi.
/// </summary>
public sealed class RetentionCleaner : IRetentionCleaner
{
    /// <summary>Khoá advisory của job dọn ("HRMRET01"); cố định để mọi Worker tranh cùng một khoá.</summary>
    public const long AdvisoryLockKey = 0x48524D5245543031;

    private const int MaxConsecutiveConflicts = 3;

    // Provider không quan hệ (InMemory của test/dev) không có advisory lock: tuần tự hoá trong process.
    private static readonly SemaphoreSlim NonRelationalGate = new(1, 1);

    private readonly AppDbContext _db;
    private readonly RetentionOptions _options;
    private readonly IReadOnlyList<IRetentionTarget> _targets;
    private readonly TimeProvider _time;
    private readonly ILogger<RetentionCleaner>? _logger;

    public RetentionCleaner(
        AppDbContext db,
        IOptions<RetentionOptions> options,
        IEnumerable<IRetentionTarget> targets,
        TimeProvider? time = null,
        ILogger<RetentionCleaner>? logger = null
    )
    {
        _db = db;
        _options = options.Value;
        _targets = targets.ToList();
        _time = time ?? TimeProvider.System;
        _logger = logger;
    }

    public async Task<RetentionReport> RunOnceAsync(CancellationToken ct)
    {
        if (!_options.Enabled)
            return RetentionReport.Disabled(_options.DryRun);

        var errors = _options.Validate();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "Cấu hình Retention không hợp lệ: " + string.Join(" ", errors)
            );

        if (!await TryAcquireAsync(ct))
        {
            _logger?.LogDebug("Retention: tiến trình khác đang dọn, bỏ qua lượt này.");
            return RetentionReport.Skipped(_options.DryRun);
        }

        try
        {
            var report = await RunLockedAsync(ct);
            LogReport(report);
            return report;
        }
        finally
        {
            await ReleaseAsync();
        }
    }

    private async Task<RetentionReport> RunLockedAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var dry = _options.DryRun;
        var state = RetentionRunState.Completed;

        var (runContents, s1) = await PurgeRunContentsAsync(now, dry, ct);
        var (requestContents, s2) = await PurgeRequestContentsAsync(now, dry, ct);
        var (deleted, s3) = await HardDeleteAsync(now, dry, ct);
        if (
            s1 == RetentionRunState.Interrupted
            || s2 == RetentionRunState.Interrupted
            || s3 == RetentionRunState.Interrupted
        )
            state = RetentionRunState.Interrupted;

        var (artifacts, targetsFailed) = await PurgeTargetsAsync(
            new RetentionContext(now, _options, dry),
            ct
        );
        if (targetsFailed)
            state = RetentionRunState.Interrupted;

        return new RetentionReport(
            state,
            dry,
            runContents,
            requestContents,
            deleted.Requests,
            deleted.Runs,
            deleted.RoutingLogs,
            artifacts
        );
    }

    /// <summary>Chạy các kho phụ; một kho lỗi không được chặn phần DB đã xong, chỉ đánh dấu <c>Failed</c>.</summary>
    private async Task<(int Artifacts, bool Failed)> PurgeTargetsAsync(
        RetentionContext context,
        CancellationToken ct
    )
    {
        var artifacts = 0;
        var failed = false;
        foreach (var target in _targets)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                artifacts += await target.PurgeAsync(context, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(
                    ex,
                    "Retention: bước dọn {Target} thất bại; sẽ thử lại ở chu kỳ sau.",
                    target.Name
                );
                failed = true;
            }
        }
        return (artifacts, failed);
    }

    // ---- Bước 1: nội dung AgentRun --------------------------------------------------------------------------------

    // Chỉ run đã kết thúc của request ở trạng thái cuối: run cũ của request đang được chạy lại vẫn còn nguyên.
    private IQueryable<AgentRun> RunContentCandidates(DateTime cutoff) =>
        _db.AgentRuns.Where(r =>
            r.PurgedAt == null
            && !_db.ReviewRounds.Any(review =>
                review.WorkRequestId == r.WorkRequestId
                && review.State != ReviewRoundState.Completed
            )
            && r.Status != AgentRunStatus.Running
            && r.Status != AgentRunStatus.WaitingForProvider
            && r.EndedUtc != null
            && r.EndedUtc < cutoff
            && _db.WorkRequests.Any(w =>
                w.Id == r.WorkRequestId
                && (
                    w.Status == WorkRequestStatus.Completed
                    || w.Status == WorkRequestStatus.Failed
                    || w.Status == WorkRequestStatus.Cancelled
                )
            )
        );

    private async Task<(int Count, RetentionRunState State)> PurgeRunContentsAsync(
        DateTime now,
        bool dry,
        CancellationToken ct
    )
    {
        if (_options.RunLog is not { } age)
            return (0, RetentionRunState.Completed);
        var cutoff = now - age;

        if (dry)
            return (await RunContentCandidates(cutoff).CountAsync(ct), RetentionRunState.Completed);

        var total = 0;
        var batchSize = _options.BatchSize;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var batch = await RunContentCandidates(cutoff)
                .OrderBy(r => r.EndedUtc)
                .ThenBy(r => r.Id)
                .Take(batchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
                break;

            var changed = batch.Count(r => r.PurgeContent(now));
            var runIds = batch.Select(r => r.Id).ToArray();
            var repairs = await _db
                .RepairAttempts.Where(r => runIds.Contains(r.ParentRunId))
                .ToListAsync(ct);
            foreach (var repair in repairs)
                repair.PurgeSummary();
            await _db.SaveChangesAsync(ct);
            _db.ChangeTracker.Clear();
            total += changed;

            if (batch.Count < batchSize)
                break;
            await PauseAsync(ct);
        }

        return (total, RetentionRunState.Completed);
    }

    // ---- Bước 2: nội dung WorkRequest -----------------------------------------------------------------------------

    private async Task<(int Count, RetentionRunState State)> PurgeRequestContentsAsync(
        DateTime now,
        bool dry,
        CancellationToken ct
    )
    {
        if (_options.CompletedRequest is not { } age)
            return (0, RetentionRunState.Completed);
        var cutoff = now - age;

        if (dry)
            return (
                await RequestContentCandidates(cutoff).CountAsync(ct),
                RetentionRunState.Completed
            );

        var total = 0;
        var conflicts = 0;
        var batchSize = _options.BatchSize;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var batch = await RequestContentCandidates(cutoff)
                .OrderBy(w => w.UpdatedUtc)
                .ThenBy(w => w.Id)
                .Take(batchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
                break;

            var changed = batch.Count(w => w.Purge(now));
            await StageRequestChildPurgeAsync(batch.Select(w => w.Id).ToArray(), ct);
            try
            {
                await _db.SaveChangesAsync(ct);
                conflicts = 0;
                total += changed;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Bên khác (retry, huỷ) vừa đổi một request trong lô: bỏ lô, truy vấn lại ở vòng sau.
                if (++conflicts >= MaxConsecutiveConflicts)
                    return (total, RetentionRunState.Interrupted);
            }
            finally
            {
                _db.ChangeTracker.Clear();
            }

            if (batch.Count < batchSize && conflicts == 0)
                break;
            await PauseAsync(ct);
        }

        return (total, RetentionRunState.Completed);
    }

    private IQueryable<WorkRequest> RequestContentCandidates(DateTime cutoff) =>
        _db.WorkRequests.Where(w =>
            w.PurgedAt == null
            && (
                w.Status == WorkRequestStatus.Completed
                || w.Status == WorkRequestStatus.Failed
                || w.Status == WorkRequestStatus.Cancelled
            )
            && !_db.ReviewRounds.Any(r =>
                r.WorkRequestId == w.Id && r.State != ReviewRoundState.Completed
            )
            && w.UpdatedUtc < cutoff
        );

    /// <summary>Dọn nội dung dữ liệu con của lô request (chưa lưu): lý do candidate, báo cáo dispatch, nội dung repo.</summary>
    private async Task StageRequestChildPurgeAsync(Guid[] workIds, CancellationToken ct)
    {
        var candidateRows = await _db
            .CandidateRuns.Where(c => workIds.Contains(c.WorkRequestId))
            .ToListAsync(ct);
        foreach (var candidate in candidateRows)
            candidate.PurgeReason();
        // Báo cáo dispatch (plan 009) chứa lý do do AI/reviewer viết: dọn nội dung = bỏ cả báo cáo.
        _db.DispatchReports.RemoveRange(
            await _db.DispatchReports.Where(r => workIds.Contains(r.WorkRequestId)).ToListAsync(ct)
        );
        var repoRows = await _db
            .WorkRequestRepos.Where(r => workIds.Contains(r.WorkRequestId))
            .ToListAsync(ct);
        foreach (var row in repoRows)
        {
            if (row.State is "Pending" or "Running")
                row.Block("Terminal request content retention");
            row.PurgeContent();
        }
    }

    // ---- Bước 3: xoá cứng -----------------------------------------------------------------------------------------

    // Chỉ xoá request đã được đánh dấu dọn VÀ ở trạng thái cuối, đủ thời gian chờ kể từ lúc đánh dấu.
    private IQueryable<WorkRequest> HardDeleteCandidates(DateTime cutoff) =>
        _db.WorkRequests.Where(w =>
            // Keep scheduled PR metadata until closure is observed; content can still be purged.
            (
                w.ScheduleId == null
                || w.PullRequestUrl == null
                || w.PullRequestState == "closed"
                || w.PullRequestState == "merged"
            )
            && !_db.ReviewRounds.Any(r =>
                r.WorkRequestId == w.Id && r.State != ReviewRoundState.Completed
            )
            && !_db.WorkRequestRepos.Any(r =>
                r.WorkRequestId == w.Id
                && r.PullRequestNumber != null
                && r.PullRequestState != "closed"
                && r.PullRequestState != "merged"
            )
            && w.PurgedAt != null
            && w.PurgedAt < cutoff
            && (
                w.Status == WorkRequestStatus.Completed
                || w.Status == WorkRequestStatus.Failed
                || w.Status == WorkRequestStatus.Cancelled
            )
        );

    private async Task<(
        (int Requests, int Runs, int RoutingLogs) Counts,
        RetentionRunState State
    )> HardDeleteAsync(DateTime now, bool dry, CancellationToken ct)
    {
        if (_options.HardDelete is not { } age)
            return ((0, 0, 0), RetentionRunState.Completed);
        var cutoff = now - age;

        if (dry)
            return (
                await CountHardDeleteAsync(HardDeleteCandidates(cutoff), ct),
                RetentionRunState.Completed
            );

        int deletedRequests = 0,
            deletedRuns = 0,
            deletedLogs = 0;
        var conflicts = 0;
        var batchSize = _options.BatchSize;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var batch = await HardDeleteCandidates(cutoff)
                .OrderBy(w => w.PurgedAt)
                .ThenBy(w => w.Id)
                .Take(batchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
                break;

            var (runCount, logCount) = await StageHardDeleteAsync(batch, ct);
            try
            {
                await _db.SaveChangesAsync(ct);
                conflicts = 0;
                deletedRequests += batch.Count;
                deletedRuns += runCount;
                deletedLogs += logCount;
            }
            catch (DbUpdateConcurrencyException)
            {
                if (++conflicts >= MaxConsecutiveConflicts)
                    return (
                        (deletedRequests, deletedRuns, deletedLogs),
                        RetentionRunState.Interrupted
                    );
            }
            finally
            {
                _db.ChangeTracker.Clear();
            }

            if (batch.Count < batchSize && conflicts == 0)
                break;
            await PauseAsync(ct);
        }

        return ((deletedRequests, deletedRuns, deletedLogs), RetentionRunState.Completed);
    }

    private async Task<(int Requests, int Runs, int RoutingLogs)> CountHardDeleteAsync(
        IQueryable<WorkRequest> candidates,
        CancellationToken ct
    )
    {
        var requests = await candidates.CountAsync(ct);
        var runs = await _db.AgentRuns.CountAsync(
            r => candidates.Any(w => w.Id == r.WorkRequestId),
            ct
        );
        var logs = await _db.RoutingDecisionLogs.CountAsync(
            l => candidates.Any(w => w.Id == l.WorkRequestId),
            ct
        );
        return (requests, runs, logs);
    }

    /// <summary>Đánh dấu xoá mọi dữ liệu con của lô request (chưa lưu); trả số run và routing log sẽ bị xoá.</summary>
    private async Task<(int Runs, int RoutingLogs)> StageHardDeleteAsync(
        List<WorkRequest> batch,
        CancellationToken ct
    )
    {
        var ids = batch.Select(w => w.Id).ToList();
        var runs = await _db.AgentRuns.Where(r => ids.Contains(r.WorkRequestId)).ToListAsync(ct);
        var logs = await _db
            .RoutingDecisionLogs.Where(l => ids.Contains(l.WorkRequestId))
            .ToListAsync(ct);

        _db.CandidateRuns.RemoveRange(
            await _db.CandidateRuns.Where(c => ids.Contains(c.WorkRequestId)).ToListAsync(ct)
        );
        _db.DispatchReports.RemoveRange(
            await _db.DispatchReports.Where(r => ids.Contains(r.WorkRequestId)).ToListAsync(ct)
        );
        var repairRunIds = runs.Select(r => r.Id).ToArray();
        var repairs = await _db
            .RepairAttempts.Where(r => repairRunIds.Contains(r.ParentRunId))
            .ToListAsync(ct);
        _db.RepairAttempts.RemoveRange(repairs);
        var receipts = await _db
            .ExternalIssueReceipts.Where(r =>
                r.WorkRequestId != null && ids.Contains(r.WorkRequestId.Value)
            )
            .ToListAsync(ct);
        foreach (var receipt in receipts)
            receipt.DetachWorkRequest();
        _db.IssueQueueJobs.RemoveRange(
            await _db
                .IssueQueueJobs.Where(j =>
                    j.WorkRequestId != null && ids.Contains(j.WorkRequestId.Value)
                )
                .ToListAsync(ct)
        );
        _db.ReviewReceipts.RemoveRange(
            await _db.ReviewReceipts.Where(r => ids.Contains(r.WorkRequestId)).ToListAsync(ct)
        );
        _db.ReviewRounds.RemoveRange(
            await _db.ReviewRounds.Where(r => ids.Contains(r.WorkRequestId)).ToListAsync(ct)
        );
        _db.WorkRequestRepos.RemoveRange(
            await _db.WorkRequestRepos.Where(r => ids.Contains(r.WorkRequestId)).ToListAsync(ct)
        );
        _db.AgentRuns.RemoveRange(runs);
        _db.RoutingDecisionLogs.RemoveRange(logs);
        _db.WorkRequests.RemoveRange(batch);
        return (runs.Count, logs.Count);
    }

    // ---- Khoá một-instance-thắng ----------------------------------------------------------------------------------

    private bool _holdsGate;
    private bool _holdsAdvisoryLock;

    private async Task<bool> TryAcquireAsync(CancellationToken ct)
    {
        if (_db.Database.IsNpgsql())
        {
            // Giữ MỘT kết nối mở trong cả lượt: advisory lock gắn với phiên (kết nối), nên mọi lệnh sau đều đi qua kết nối này.
            await _db.Database.OpenConnectionAsync(ct);
            try
            {
                var got = await _db
                    .Database.SqlQuery<bool>(
                        $"SELECT pg_try_advisory_lock({AdvisoryLockKey}) AS \"Value\""
                    )
                    .SingleAsync(ct);
                if (got)
                {
                    _holdsAdvisoryLock = true;
                    return true;
                }
            }
            catch
            {
                await _db.Database.CloseConnectionAsync();
                throw;
            }

            await _db.Database.CloseConnectionAsync();
            return false;
        }

        _holdsGate = await NonRelationalGate.WaitAsync(0, ct);
        return _holdsGate;
    }

    private async Task ReleaseAsync()
    {
        if (_holdsAdvisoryLock)
        {
            _holdsAdvisoryLock = false;
            try
            {
                await _db
                    .Database.SqlQuery<bool>(
                        $"SELECT pg_advisory_unlock({AdvisoryLockKey}) AS \"Value\""
                    )
                    .SingleAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                // Kết nối hỏng: server tự nhả khoá khi phiên kết thúc.
                _logger?.LogDebug(
                    ex,
                    "Retention: không nhả được advisory lock; khoá sẽ tự nhả khi kết nối đóng."
                );
            }
            finally
            {
                await _db.Database.CloseConnectionAsync();
            }
        }

        if (_holdsGate)
        {
            _holdsGate = false;
            NonRelationalGate.Release();
        }
    }

    private Task PauseAsync(CancellationToken ct) =>
        _options.BatchPause > TimeSpan.Zero
            ? Task.Delay(_options.BatchPause, ct)
            : Task.CompletedTask;

    private void LogReport(RetentionReport r)
    {
        var prefix = r.DryRun
            ? "Retention DRY-RUN (không thay đổi dữ liệu), sẽ dọn"
            : "Retention đã dọn";
        var level =
            r.TotalAffected > 0 || r.State == RetentionRunState.Interrupted
                ? LogLevel.Information
                : LogLevel.Debug;
        _logger?.Log(
            level,
            "{Prefix}: nội dung run {Runs}, nội dung request {Requests}, xoá cứng request {Deleted} (run {DeletedRuns}, routing log {DeletedLogs}), artifact {Artifacts}; trạng thái {State}.",
            prefix,
            r.RunContentsPurged,
            r.RequestContentsPurged,
            r.RequestsDeleted,
            r.RunsDeleted,
            r.RoutingLogsDeleted,
            r.ArtifactsPurged,
            r.State
        );
    }
}
