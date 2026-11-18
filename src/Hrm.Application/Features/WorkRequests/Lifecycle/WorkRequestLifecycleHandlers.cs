using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Notifications;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.WorkRequests.Lifecycle;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Skip, int Take);

public sealed class ListWorkRequestsHandler
{
    public const int MaxTake = 100;
    private readonly IWorkRepository _repo;

    public ListWorkRequestsHandler(IWorkRepository repo) => _repo = repo;

    public async Task<PagedResult<WorkRequestDto>> HandleAsync(
        WorkRequestStatus? status,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, MaxTake);
        var (items, total) = await _repo.ListAsync(status, skip, take, ct);
        var dtos = items
            .Select(w => new WorkRequestDto(
                w.Id,
                w.Title,
                w.Status,
                w.Summary,
                w.UpdatedUtc,
                w.ProjectId,
                w.PullRequestUrl,
                w.PullRequestNumber,
                w.PullRequestState,
                Source: w.Source,
                ScheduleId: w.ScheduleId,
                ScheduleRunId: w.ScheduleRunId
            ))
            .ToList();
        return new PagedResult<WorkRequestDto>(dtos, total, skip, take);
    }
}

/// <summary>Danh sách work request giới hạn trong các project mà người gọi được phép đọc.</summary>
public sealed class ListProjectWorkRequestsHandler
{
    private readonly Abstractions.Tenancy.IWorkRequestQueries _queries;

    public ListProjectWorkRequestsHandler(Abstractions.Tenancy.IWorkRequestQueries queries) =>
        _queries = queries;

    public async Task<PagedResult<WorkRequestDto>> HandleAsync(
        IReadOnlyCollection<Guid> projectIds,
        WorkRequestStatus? status,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, ListWorkRequestsHandler.MaxTake);
        var (items, total) = await _queries.ListAsync(projectIds, status, skip, take, ct);
        var dtos = items
            .Select(w => new WorkRequestDto(
                w.Id,
                w.Title,
                w.Status,
                w.Summary,
                w.UpdatedUtc,
                w.ProjectId,
                w.PullRequestUrl,
                w.PullRequestNumber,
                w.PullRequestState,
                Source: w.Source,
                ScheduleId: w.ScheduleId,
                ScheduleRunId: w.ScheduleRunId
            ))
            .ToList();
        return new PagedResult<WorkRequestDto>(dtos, total, skip, take);
    }
}

public enum LifecycleOutcome
{
    Ok,
    NotFound,
    Conflict,
    QuotaExceeded,
}

public sealed record LifecycleResult(
    LifecycleOutcome Outcome,
    Guid? Id = null,
    string? Error = null,
    TimeSpan? RetryAfter = null
);

public sealed class CancelWorkRequestHandler
{
    private const int MaxConflictRetries = 3;

    private readonly IWorkRepository _repo;
    private readonly IEventOutbox _outbox;
    private readonly INotificationOutbox? _notifications;
    private readonly IAuditLog? _audit;

    /// <param name="notifications">Phát thông báo khi request Queued bị huỷ ngay (plan 020). Null (dựng tay, test) = không thông báo.</param>
    public CancelWorkRequestHandler(
        IWorkRepository repo,
        IEventOutbox outbox,
        INotificationOutbox? notifications = null,
        IAuditLog? audit = null
    )
    {
        _repo = repo;
        _outbox = outbox;
        _notifications = notifications;
        _audit = audit;
    }

    // Giữ tương thích với caller của plan 025 dùng IAuditLog ở vị trí đối số thứ ba.
    public CancelWorkRequestHandler(IWorkRepository repo, IEventOutbox outbox, IAuditLog audit)
        : this(repo, outbox, notifications: null, audit: audit) { }

    public async Task<LifecycleResult> HandleAsync(
        Guid id,
        string correlationId,
        CancellationToken ct
    )
    {
        // Worker có thể chốt trạng thái cuối đúng lúc API ghi: xung đột thì đọc lại và quyết định lại.
        for (var attempt = 0; attempt < MaxConflictRetries; attempt++)
        {
            var w = await _repo.GetAsync(id, ct);
            if (w is null)
                return new LifecycleResult(LifecycleOutcome.NotFound);

            var result = await TryCancelAsync(w, correlationId, ct);
            if (result is not null)
                return result;
        }

        return new LifecycleResult(
            LifecycleOutcome.Conflict,
            id,
            "Request đang thay đổi liên tục, hãy thử lại."
        );
    }

    /// <summary>Một lần huỷ trên bản đọc hiện tại; null khi lưu bị xung đột và cần đọc lại.</summary>
    private async Task<LifecycleResult?> TryCancelAsync(
        WorkRequest w,
        string correlationId,
        CancellationToken ct
    )
    {
        var id = w.Id;
        var before = w.Status;
        try
        {
            w.RequestCancel();
        }
        catch (InvalidOperationException ex)
        {
            return new LifecycleResult(LifecycleOutcome.Conflict, id, ex.Message);
        }

        await NotifyCancelAsync(w, correlationId, ct);

        // Audit (plan 025): cùng transaction; xung đột thì repository bỏ cả dòng này và vòng lặp ghi lại ở lần sau.
        _audit?.Append(
            new AuditRecord(
                AuditActions.WorkRequestCancel,
                AuditTargetTypes.WorkRequest,
                id.ToString("D"),
                Metadata: new Dictionary<string, object?>
                {
                    ["from"] = before,
                    ["to"] = w.Status,
                    ["projectId"] = w.ProjectId,
                },
                TenantId: w.TenantId,
                CorrelationId: correlationId
            )
        );

        try
        {
            await _repo.UpdateAsync(w, ct);
            return new LifecycleResult(LifecycleOutcome.Ok, id);
        }
        catch (ConcurrencyConflictException)
        {
            return null; // lặp lại với bản mới nhất
        }
    }

    private async Task NotifyCancelAsync(WorkRequest w, string correlationId, CancellationToken ct)
    {
        // Outbox: sự kiện huỷ được lưu cùng transaction với việc đổi trạng thái sang Cancelling.
        if (w.Status == WorkRequestStatus.Cancelling)
        {
            _outbox.Enqueue(
                new WorkRequestCancelRequestedEvent(
                    Guid.NewGuid(),
                    DateTime.UtcNow,
                    correlationId,
                    w.Id,
                    w.TenantId
                )
            );
            return;
        }
        // Request Queued bị huỷ ngay (không có Worker nào chốt trạng thái cuối): thông báo cùng transaction.
        await _notifications.NotifyTerminalAsync(w, correlationId, ct);
    }
}

public enum RetryMode
{
    Requeue,
    NewRequest,
}

public sealed class RetryWorkRequestHandler
{
    private readonly IWorkRepository _repo;
    private readonly IEventOutbox _outbox;
    private readonly IProjectRepository? _projects;
    private readonly IProjectQuota? _quota;
    private readonly IAuditLog? _audit;

    /// <param name="projects">Cùng với <paramref name="quota"/>: kiểm tra hạn mức của project khi retry tạo thêm/đưa lại vào hàng đợi.</param>
    public RetryWorkRequestHandler(
        IWorkRepository repo,
        IEventOutbox outbox,
        IProjectRepository? projects = null,
        IProjectQuota? quota = null,
        IAuditLog? audit = null
    )
    {
        _repo = repo;
        _outbox = outbox;
        _projects = projects;
        _quota = quota;
        _audit = audit;
    }

    public async Task<LifecycleResult> HandleAsync(
        Guid id,
        RetryMode mode,
        string correlationId,
        CancellationToken ct
    )
    {
        var w = await _repo.GetAsync(id, ct);
        if (w is null)
            return new LifecycleResult(LifecycleOutcome.NotFound);
        if (NotRetryable(w, id, mode) is { } notRetryable)
            return notRetryable;
        if (await QuotaBlockAsync(w, id, mode, ct) is { } quotaBlock)
            return quotaBlock;

        var targetId = mode == RetryMode.NewRequest ? Guid.NewGuid() : id;
        EnqueueAndAudit(w, mode, targetId, correlationId);

        if (mode == RetryMode.NewRequest)
        {
            await AddReplacementAsync(w, targetId, ct);
            return new LifecycleResult(LifecycleOutcome.Ok, targetId);
        }
        return await RequeueAsync(w, ct) ?? new LifecycleResult(LifecycleOutcome.Ok, targetId);
    }

    private static LifecycleResult? NotRetryable(WorkRequest w, Guid id, RetryMode mode)
    {
        if (w.ScheduleId != null && mode == RetryMode.NewRequest)
            return new LifecycleResult(
                LifecycleOutcome.Conflict,
                id,
                "Scheduled requests must requeue with their original budget snapshot."
            );

        if (w.Status is not (WorkRequestStatus.Failed or WorkRequestStatus.Cancelled))
            return new LifecycleResult(
                LifecycleOutcome.Conflict,
                id,
                $"Only Failed or Cancelled requests can be retried (current: {w.Status})."
            );

        // Nội dung đã bị dọn theo chính sách lưu giữ (plan 018): không còn mô tả để chạy lại, cả Requeue lẫn NewRequest.
        if (w.PurgedAt is not null)
            return new LifecycleResult(
                LifecycleOutcome.Conflict,
                id,
                "Request đã bị dọn nội dung theo chính sách lưu giữ dữ liệu (Retention) nên không chạy lại được; hãy tạo request mới."
            );
        return null;
    }

    private async Task<LifecycleResult?> QuotaBlockAsync(
        WorkRequest w,
        Guid id,
        RetryMode mode,
        CancellationToken ct
    )
    {
        if (
            _projects is null
            || _quota is null
            || await _projects.GetAsync(w.ProjectId, ct) is not { } project
        )
            return null;
        try
        {
            if (mode == RetryMode.NewRequest)
                await _quota.EnsureCanCreateAsync(project, ct);
            else
                await _quota.EnsureCanQueueAsync(project, ct);
            return null;
        }
        catch (QuotaExceededException ex)
        {
            return new LifecycleResult(
                LifecycleOutcome.QuotaExceeded,
                id,
                ex.Message,
                ex.RetryAfter
            );
        }
        catch (ProjectConfigurationException ex)
        {
            return new LifecycleResult(LifecycleOutcome.Conflict, id, ex.Message);
        }
    }

    private void EnqueueAndAudit(WorkRequest w, RetryMode mode, Guid targetId, string correlationId)
    {
        // Outbox: sự kiện được lưu cùng transaction với việc tạo/đưa request về Queued.
        _outbox.Enqueue(
            new WorkRequestCreatedEvent(
                Guid.NewGuid(),
                DateTime.UtcNow,
                correlationId,
                targetId,
                w.Title,
                w.TenantId,
                w.ProjectId
            )
        );

        // Audit (plan 025): cùng transaction với việc tạo/đưa request về Queued. Đối tượng là request gốc; request mới (nếu có) nằm trong metadata.
        _audit?.Append(
            new AuditRecord(
                AuditActions.WorkRequestRetry,
                AuditTargetTypes.WorkRequest,
                w.Id.ToString("D"),
                Metadata: new Dictionary<string, object?>
                {
                    ["mode"] = mode,
                    ["from"] = w.Status,
                    ["newRequestId"] = mode == RetryMode.NewRequest ? targetId : null,
                    ["projectId"] = w.ProjectId,
                },
                TenantId: w.TenantId,
                CorrelationId: correlationId
            )
        );
    }

    private async Task AddReplacementAsync(WorkRequest w, Guid targetId, CancellationToken ct)
    {
        var replacement = new WorkRequest(
            targetId,
            w.TenantId,
            w.ProjectId,
            w.Title,
            w.Description,
            w.RepoUrl,
            w.Branch,
            w.Mode
        );
        if (w.ReposJson is not null)
            replacement.SetRepositories(w.ReposJson, w.IntegrationCommandsJson ?? "[]");
        await _repo.AddAsync(replacement, ct);
    }

    /// <summary>Đưa request về Queued; trả kết quả Conflict khi hai lần retry đồng thời, null khi thành công.</summary>
    private async Task<LifecycleResult?> RequeueAsync(WorkRequest w, CancellationToken ct)
    {
        w.Requeue();
        try
        {
            await _repo.UpdateAsync(w, ct);
            return null;
        }
        catch (ConcurrencyConflictException)
        {
            // Hai lần retry đồng thời: bên kia thắng, request đã về Queued.
            return new LifecycleResult(
                LifecycleOutcome.Conflict,
                w.Id,
                "Request vừa được thay đổi bởi yêu cầu khác."
            );
        }
    }
}
