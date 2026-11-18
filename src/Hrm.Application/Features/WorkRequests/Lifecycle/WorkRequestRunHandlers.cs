using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Leasing;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Notifications;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Audit;
using Hrm.Domain.Tasks;
using Microsoft.Extensions.Logging;

namespace Hrm.Application.Features.WorkRequests.Lifecycle;

/// <summary>
/// Chạy một WorkRequest dưới token huỷ riêng và cập nhật trạng thái cuối (Completed/Failed/Cancelled).
/// Nhận việc bằng cập nhật có điều kiện (token đồng thời) nên nhiều Worker/bản giao trùng không bao giờ chạy cùng một request;
/// giữ lease và gia hạn định kỳ (heartbeat) trong lúc chạy; tắt êm thì trả request về Queued.
/// </summary>
public sealed class RunWorkRequestHandler
{
    private const int MaxConflictRetries = 5;

    private readonly IWorkRepository _repo;
    private readonly RunCancellationRegistry _registry;
    private readonly IWorkLeaseStore? _leases;
    private readonly LeaseOptions _lease;
    private readonly TimeProvider _time;
    private readonly ILogger<RunWorkRequestHandler>? _logger;
    private readonly IRunAdmission? _admission;
    private readonly INotificationOutbox? _notifications;
    private readonly IAuditLog? _audit;

    /// <param name="admission">
    /// Giới hạn run đồng thời theo project/tenant (plan 015). Khi không admit, <c>HandleAsync</c> trả <see cref="WorkRequestStatus.Queued"/>
    /// và KHÔNG chạy gì: caller (consumer) hoãn message để request tenant khác được xử lý trước.
    /// </param>
    /// <param name="notifications">
    /// Phát thông báo ra ngoài (plan 020) cùng transaction với lần lưu trạng thái cuối. Null = không thông báo.
    /// </param>
    /// <param name="audit">
    /// Nhật ký kiểm toán (plan 025): mỗi lần đổi trạng thái run (started/completed/failed/cancelled/requeued/blocked) được
    /// lưu CÙNG transaction với lần cập nhật WorkRequest tương ứng.
    public RunWorkRequestHandler(
        IWorkRepository repo,
        RunCancellationRegistry registry,
        IWorkLeaseStore? leases = null,
        LeaseOptions? lease = null,
        TimeProvider? time = null,
        ILogger<RunWorkRequestHandler>? logger = null,
        IRunAdmission? admission = null,
        INotificationOutbox? notifications = null,
        IAuditLog? audit = null
    )
    {
        _repo = repo;
        _registry = registry;
        _leases = leases;
        _lease = lease ?? new LeaseOptions();
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _admission = admission;
        _notifications = notifications;
        _audit = audit;
    }

    public Task<WorkRequestStatus?> HandleAsync(
        Guid id,
        Func<WorkRequest, CancellationToken, Task> execute,
        CancellationToken stoppingToken
    ) =>
        HandleAsync(
            id,
            async (w, t) =>
            {
                await execute(w, t);
                return "Completed";
            },
            stoppingToken
        );

    /// <summary>Like the overload above, but <paramref name="execute"/> returns the summary stored on completion.</summary>
    public async Task<WorkRequestStatus?> HandleAsync(
        Guid id,
        Func<WorkRequest, CancellationToken, Task<string>> execute,
        CancellationToken stoppingToken
    )
    {
        var w = await _repo.GetAsync(id, CancellationToken.None);
        if (w is null)
            return null;
        if (w.Status != WorkRequestStatus.Queued)
            return w.Status; // đã huỷ/chạy rồi: bỏ qua

        if (
            _admission is not null
            && !(await _admission.TryAdmitAsync(w, CancellationToken.None)).Admitted
        )
            return WorkRequestStatus.Queued; // chưa tới lượt (hạn mức đồng thời): còn nguyên trạng thái Queued để hoãn

        var owner = _lease.OwnerId;
        if (!await TryClaimAsync(w, owner))
            return (await _repo.GetStatusAsync(id, CancellationToken.None))?.Status;

        using var reg = _registry.Register(id, stoppingToken);
        var outcome = await ExecuteWithLeaseAsync(
            w,
            owner,
            execute,
            new RunTokens(reg.Token, stoppingToken)
        );
        await SettleAsync(id, owner, outcome, stoppingToken);
        return (await _repo.GetStatusAsync(id, CancellationToken.None))?.Status;
    }

    /// <summary>Nhận việc: đánh dấu Running kèm lease và dòng audit. False khi thua cuộc đua nhận việc.</summary>
    private async Task<bool> TryClaimAsync(WorkRequest w, string owner)
    {
        try
        {
            w.MarkRunning(owner, _time.GetUtcNow().UtcDateTime + _lease.LeaseDuration);
            StageRunAudit(
                w,
                owner,
                AuditActions.RunStarted,
                AuditOutcome.Success,
                new Dictionary<string, object?>
                {
                    ["attempt"] = w.Attempts,
                    ["projectId"] = w.ProjectId,
                }
            );
            await _repo.UpdateAsync(w, CancellationToken.None);
            return true;
        }
        catch (ConcurrencyConflictException)
        {
            // Thua cuộc đua nhận việc (Worker khác nhận trước hoặc API vừa huỷ): không chạy.
            _logger?.LogInformation(
                "WorkRequest {Id} đã được tiến trình khác nhận/đổi; bỏ qua.",
                w.Id
            );
            return false;
        }
    }

    /// <summary>Kết cục của một lần thực thi, tách các trường hợp loại trừ nhau.</summary>
    private sealed class RunOutcome
    {
        public string? Summary { get; set; }
        public Exception? Failure { get; set; }
        public bool Cancelled { get; set; }
        public bool ShuttingDown { get; set; }
        public bool AwaitingApproval { get; set; }
        public bool LeaseLost { get; set; }
    }

    /// <summary>Token huỷ riêng của run (huỷ từ API/lease) và token dừng của host (tắt Worker).</summary>
    private readonly record struct RunTokens(CancellationToken Run, CancellationToken Stopping);

    private async Task<RunOutcome> ExecuteWithLeaseAsync(
        WorkRequest w,
        string owner,
        Func<WorkRequest, CancellationToken, Task<string>> execute,
        RunTokens tokens
    )
    {
        var (runToken, stoppingToken) = tokens;
        var id = w.Id;
        var outcome = new RunOutcome();
        using var heartbeatStop = new CancellationTokenSource();
        var heartbeat = _leases is null
            ? Task.CompletedTask
            : KeepLeaseAsync(
                id,
                owner,
                heartbeatStop.Token,
                () =>
                {
                    outcome.LeaseLost = true;
                    _registry.Cancel(id); // tiến trình cũ bị huỷ khi lease đã bị thu hồi
                }
            );

        try
        {
            outcome.Summary = await execute(w, runToken);
        }
        catch (ApprovalPausedException)
        {
            outcome.AwaitingApproval = true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            outcome.ShuttingDown = true; // worker đang tắt
        }
        catch (OperationCanceledException)
        {
            outcome.Cancelled = true;
        }
        catch (Exception ex)
        {
            outcome.Failure = ex;
        }
        finally
        {
            heartbeatStop.Cancel();
            try
            {
                await heartbeat;
            }
            catch (OperationCanceledException) { }
        }
        return outcome;
    }

    private async Task SettleAsync(
        Guid id,
        string owner,
        RunOutcome outcome,
        CancellationToken stoppingToken
    )
    {
        if (outcome.LeaseLost)
        {
            // Request đã bị thu hồi và có thể đang chạy ở Worker khác: không ghi đè trạng thái của họ.
            _logger?.LogWarning(
                "WorkRequest {Id} mất lease giữa chừng; bỏ kết quả của run này.",
                id
            );
            return;
        }
        if (outcome.AwaitingApproval)
            return;

        if (outcome.ShuttingDown)
        {
            // Trả request về Queued (nhả lease) để message được giao lại cho Worker khác nhận ngay.
            await ReleaseQuietlyAsync(id, owner);
            stoppingToken.ThrowIfCancellationRequested();
        }

        var failure = outcome.Failure;
        var summary = outcome.Summary;
        if (outcome.Cancelled)
            await FinishAsync(id, owner, x => x.MarkCancelled());
        else if (failure is not null)
            await FinishAsync(
                id,
                owner,
                x =>
                    x.MarkFailed(
                        Execution.SecretRedactor.Truncate(
                            Execution.SecretRedactor.Redact(failure.Message),
                            2000
                        )
                    ),
                failure
            );
        else
            await FinishAsync(
                id,
                owner,
                x => x.MarkCompleted(string.IsNullOrWhiteSpace(summary) ? "Completed" : summary)
            );
    }

    private async Task ReleaseQuietlyAsync(Guid id, string owner)
    {
        try
        {
            await ReleaseAsync(id, owner);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(
                ex,
                "Không nhả được lease của {Id}; reaper sẽ thu hồi khi hết hạn.",
                id
            );
        }
    }

    private async Task ReleaseAsync(Guid id, string owner)
    {
        for (var attempt = 0; attempt < MaxConflictRetries; attempt++)
        {
            var w = await _repo.GetAsync(id, CancellationToken.None);
            if (w is null || w.Status != WorkRequestStatus.Running)
                return;
            if (w.LeaseOwner is not null && w.LeaseOwner != owner)
                return;

            w.ReleaseLease();
            StageRunAudit(
                w,
                owner,
                AuditActions.RunRequeued,
                AuditOutcome.Success,
                new Dictionary<string, object?>
                {
                    ["reason"] = "worker_shutdown",
                    ["projectId"] = w.ProjectId,
                }
            );
            try
            {
                await _repo.UpdateAsync(w, CancellationToken.None);
                return;
            }
            catch (ConcurrencyConflictException)
            {
                // API vừa đổi (vd. huỷ): đọc lại và quyết định lại
            }
        }
    }

    /// <summary>Đánh dấu Failed kèm lý do khi message bị đưa vào dead-letter (Queued/Running → Failed).</summary>
    public async Task FailAsync(Guid id, string reason)
    {
        var safe = Execution.SecretRedactor.Truncate(Execution.SecretRedactor.Redact(reason), 2000);
        for (var attempt = 0; attempt < MaxConflictRetries; attempt++)
        {
            var w = await _repo.GetAsync(id, CancellationToken.None);
            if (
                w is null
                || w.IsTerminal
                || w.Status is WorkRequestStatus.Cancelling or WorkRequestStatus.AwaitingApproval
            )
                return;
            if (w.Status == WorkRequestStatus.Queued)
                w.MarkRunning();
            w.MarkFailed(safe);
            await _notifications.NotifyTerminalAsync(w, null, CancellationToken.None);
            StageRunAudit(
                w,
                _lease.OwnerId,
                AuditActions.RunFailed,
                AuditOutcome.Failed,
                new Dictionary<string, object?>
                {
                    ["reason"] = "dead_lettered",
                    ["projectId"] = w.ProjectId,
                }
            );
            try
            {
                await _repo.UpdateAsync(w, CancellationToken.None);
                return;
            }
            catch (ConcurrencyConflictException)
            {
                // đọc lại và quyết định lại
            }
        }
    }

    /// <summary>
    /// Ghi trạng thái cuối. Đọc lại bản mới nhất từ DB (đã được repository bỏ cache khi xung đột) để thấy
    /// Cancelling do API ghi trong lúc chạy, và bỏ qua nếu request đã bị thu hồi cho worker khác.
    /// </summary>
    private async Task FinishAsync(
        Guid id,
        string owner,
        Action<WorkRequest> transition,
        Exception? failure = null
    )
    {
        for (var attempt = 0; attempt < MaxConflictRetries; attempt++)
        {
            var w = await _repo.GetAsync(id, CancellationToken.None);
            if (w is null || w.IsTerminal)
                return;
            if (w.Status is not (WorkRequestStatus.Running or WorkRequestStatus.Cancelling))
                return; // đã bị thu hồi về Queued
            if (w.LeaseOwner is not null && w.LeaseOwner != owner)
                return; // worker khác đang giữ

            if (w.Status == WorkRequestStatus.Cancelling)
                w.MarkCancelled();
            else
                transition(w);

            // Thông báo cùng transaction với lần lưu trạng thái cuối: đúng một lần cho mỗi lần chốt thành công
            // (xung đột → repository xoá tracker nên hàng thông báo đã staged cũng bị bỏ và vòng lặp dựng lại).
            await _notifications.NotifyTerminalAsync(w, null, CancellationToken.None);

            StageFinishAudit(w, owner, failure);
            try
            {
                await _repo.UpdateAsync(w, CancellationToken.None);
                return;
            }
            catch (ConcurrencyConflictException)
            {
                // API huỷ/reaper thu hồi đúng lúc ghi: lặp lại với bản mới.
            }
        }

        _logger?.LogWarning(
            "Không chốt được trạng thái cuối của WorkRequest {Id} sau {Max} lần xung đột; reaper sẽ xử lý.",
            id,
            MaxConflictRetries
        );
    }

    /// <summary>Stage dòng audit cho một lần đổi trạng thái run; tác nhân là Worker (<paramref name="owner"/> = định danh tiến trình).</summary>
    private void StageRunAudit(
        WorkRequest w,
        string owner,
        string action,
        AuditOutcome outcome,
        Dictionary<string, object?> metadata
    ) =>
        _audit?.Append(
            new AuditRecord(
                action,
                AuditTargetTypes.WorkRequest,
                w.Id.ToString("D"),
                outcome,
                metadata,
                TenantId: w.TenantId,
                Actor: AuditActor.Worker(owner)
            )
        );

    /// <summary>
    /// Dòng audit cho trạng thái cuối vừa chuyển tới (đã áp lên <paramref name="w"/> nhưng chưa lưu): completed / failed /
    /// cancelled, hoặc blocked khi run bị chặn có chủ đích (<see cref="RunBlockedException"/>).
    /// </summary>
    private void StageFinishAudit(WorkRequest w, string owner, Exception? failure)
    {
        if (_audit is null)
            return;

        var metadata = new Dictionary<string, object?>
        {
            ["projectId"] = w.ProjectId,
            ["attempts"] = w.Attempts,
        };
        switch (w.Status)
        {
            case WorkRequestStatus.Completed:
                StageRunAudit(w, owner, AuditActions.RunCompleted, AuditOutcome.Success, metadata);
                break;
            case WorkRequestStatus.Cancelled:
                StageRunAudit(w, owner, AuditActions.RunCancelled, AuditOutcome.Success, metadata);
                break;
            case WorkRequestStatus.Failed when failure is RunBlockedException blocked:
                metadata["reason"] = blocked.Reason;
                StageRunAudit(w, owner, AuditActions.RunBlocked, AuditOutcome.Denied, metadata);
                break;
            case WorkRequestStatus.Failed:
                if (failure is Execution.WorkRequestExecutionException exec)
                    metadata["failureKind"] = exec.Kind;
                StageRunAudit(w, owner, AuditActions.RunFailed, AuditOutcome.Failed, metadata);
                break;
        }
    }

    private async Task KeepLeaseAsync(Guid id, string owner, CancellationToken stop, Action onLost)
    {
        using var timer = new PeriodicTimer(_lease.RenewInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                bool renewed;
                try
                {
                    renewed = await _leases!.RenewAsync(id, owner, _lease.LeaseDuration, stop);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // DB tạm lỗi: giữ nguyên, thử lại nhịp sau. Nếu kéo dài quá hạn lease thì request sẽ bị thu hồi
                    // và nhịp gia hạn đầu tiên sau khi DB lại lên sẽ báo mất lease.
                    _logger?.LogWarning(ex, "Gia hạn lease của {Id} lỗi; thử lại nhịp sau.", id);
                    continue;
                }

                if (!renewed)
                {
                    onLost();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // run đã kết thúc
        }
    }
}

/// <summary>Xử lý sự kiện huỷ: kích hoạt token của run đang chạy trong worker này.</summary>
public sealed class HandleCancelRequestedHandler
{
    private readonly RunCancellationRegistry _registry;
    private readonly IWorkRepository _repo;
    private readonly TimeProvider _time;
    private readonly INotificationOutbox? _notifications;
    private readonly IAuditLog? _audit;
    private readonly LeaseOptions _lease;

    public HandleCancelRequestedHandler(
        RunCancellationRegistry registry,
        IWorkRepository repo,
        TimeProvider? time = null,
        INotificationOutbox? notifications = null,
        IAuditLog? audit = null,
        LeaseOptions? lease = null
    )
    {
        _registry = registry;
        _repo = repo;
        _time = time ?? TimeProvider.System;
        _notifications = notifications;
        _audit = audit;
        _lease = lease ?? new LeaseOptions();
    }

    // Tương thích với chữ ký cũ của plan 025: (registry, repo, time, audit, lease).
    public HandleCancelRequestedHandler(
        RunCancellationRegistry registry,
        IWorkRepository repo,
        TimeProvider? time,
        IAuditLog audit,
        LeaseOptions? lease
    )
        : this(registry, repo, time, notifications: null, audit: audit, lease: lease) { }

    public async Task HandleAsync(Guid id, CancellationToken ct)
    {
        if (_registry.Cancel(id))
            return;

        // Không có run trong worker này. Sự kiện huỷ tới MỌI worker nên nếu worker khác đang giữ lease còn hạn
        // thì để chính nó chốt; chỉ chốt Cancelled khi không ai giữ (hoặc lease đã hết hạn).
        var w = await _repo.GetAsync(id, ct);
        if (w is not { Status: WorkRequestStatus.Cancelling })
            return;
        if (
            w.LeaseOwner is not null
            && w.LeaseExpiresUtc is { } expires
            && expires > _time.GetUtcNow().UtcDateTime
        )
            return;

        w.MarkCancelled();
        await _notifications.NotifyTerminalAsync(w, null, ct);
        _audit?.Append(
            new AuditRecord(
                AuditActions.RunCancelled,
                AuditTargetTypes.WorkRequest,
                w.Id.ToString("D"),
                Metadata: new Dictionary<string, object?>
                {
                    ["projectId"] = w.ProjectId,
                    ["finalizedWithoutRun"] = true,
                },
                TenantId: w.TenantId,
                Actor: AuditActor.Worker(_lease.OwnerId)
            )
        );
        try
        {
            await _repo.UpdateAsync(w, ct);
        }
        catch (ConcurrencyConflictException)
        {
            // worker giữ request vừa tự chốt
        }
    }
}
