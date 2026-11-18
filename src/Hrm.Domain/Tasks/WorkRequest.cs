using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Tasks;

/// <summary>Kết quả khi kiểm tra một request có lease đã hết hạn (worker giữ nó đã chết hoặc mất kết nối).</summary>
public enum LeaseExpiryOutcome
{
    /// <summary>Không có lease, hoặc lease còn hạn, hoặc request không còn Running/Cancelling: không làm gì.</summary>
    NotExpired,

    /// <summary>Đưa về Queued để Worker khác nhận lại.</summary>
    Requeued,

    /// <summary>Đã mất lease quá số lần cho phép: Failed.</summary>
    Failed,

    /// <summary>Đang Cancelling mà worker giữ đã chết: chốt Cancelled.</summary>
    Cancelled,
}

public sealed class WorkRequest : AggregateRoot<Guid>, ITenantScoped
{
    /// <summary>Tenant sở hữu. Constructor cũ (không chỉ định) dùng tenant/project mặc định để dữ liệu và test có trước plan 015 vẫn hợp lệ.</summary>
    public Guid TenantId { get; private set; } = DefaultIds.TenantId;
    public Guid ProjectId { get; private set; } = DefaultIds.ProjectId;
    public string Title { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public WorkRequestStatus Status { get; private set; } = WorkRequestStatus.Queued;
    public string? Summary { get; private set; }
    public string? RepoUrl { get; private set; }
    public string? Branch { get; private set; }
    public string? Mode { get; private set; }
    public string? ExternalSystem { get; private set; }
    public string? ExternalKey { get; private set; }
    public string? ExternalUrl { get; private set; }
    public string? ExternalConnection { get; private set; }
    public long IssueReportSequence { get; private set; }
    public string? LastIssueStateHash { get; private set; }
    public Hrm.Domain.Issues.ExternalReference? ExternalRef =>
        ExternalSystem is null
            ? null
            : new(ExternalSystem, ExternalKey!, ExternalUrl!, ExternalConnection!);

    public void SetExternalReference(Hrm.Domain.Issues.ExternalReference reference)
    {
        reference.Validate();
        if (ExternalRef is { } existing && existing != reference)
            throw new InvalidOperationException("External reference is immutable.");
        ExternalSystem = reference.System;
        ExternalKey = reference.Key;
        ExternalUrl = reference.Url;
        ExternalConnection = reference.Connection;
    }

    public bool AdvanceIssueReport(string hash)
    {
        if (ExternalRef is null || hash == LastIssueStateHash)
            return false;
        IssueReportSequence = checked(IssueReportSequence + 1);
        LastIssueStateHash = hash;
        return true;
    }

    public string? ReposJson { get; private set; }
    public string? IntegrationCommandsJson { get; private set; }

    public void SetRepositories(string reposJson, string integrationJson)
    {
        if (ReposJson is not null || reposJson.Length > 32000 || integrationJson.Length > 12000)
            throw new InvalidOperationException("Repository declaration is immutable and bounded.");
        ReposJson = reposJson;
        IntegrationCommandsJson = integrationJson;
        Touch();
    }

    public string? PullRequestUrl { get; private set; }
    public int? PullRequestNumber { get; private set; }
    public string? PullRequestState { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public Guid? ScheduleId { get; private set; }
    public Guid? ScheduleRunId { get; private set; }
    public decimal? ScheduleBudgetPerRun { get; private set; }
    public decimal? ScheduleBudgetPerMonth { get; private set; }
    public DateTime? ScheduleBudgetMonthUtc { get; private set; }
    public string? Source => ScheduleId != null ? "scheduled" : null;

    public void AttachSchedule(
        Hrm.Domain.Schedules.Schedule schedule,
        Hrm.Domain.Schedules.ScheduleRun run
    )
    {
        if (
            ScheduleId != null
            || Status != WorkRequestStatus.Queued
            || schedule.TenantId != TenantId
            || schedule.ProjectId != ProjectId
            || run.ScheduleId != schedule.Id
        )
            throw new ArgumentException("Invalid immutable schedule snapshot.");
        ScheduleId = schedule.Id;
        ScheduleRunId = run.Id;
        ScheduleBudgetPerRun = schedule.MaxBudgetPerRun;
        ScheduleBudgetPerMonth = schedule.MaxBudgetPerMonth;
        ScheduleBudgetMonthUtc = run.BudgetMonthUtc;
    }

    public Guid? PreviewId { get; private set; }
    public string? PreviewPlan { get; private set; }

    public void AttachPreview(Guid id, string plan)
    {
        if (
            PreviewId != null
            || id == Guid.Empty
            || string.IsNullOrWhiteSpace(plan)
            || plan.Length > 16000
            || Status != WorkRequestStatus.Queued
        )
            throw new ArgumentException("Invalid immutable preview snapshot.");
        PreviewId = id;
        PreviewPlan = plan;
    }

    /// <summary>
    /// Bật/tắt chèn ngữ cảnh mã từ chỉ mục vào prompt cho request này (plan 010). null = theo cấu hình mặc định
    /// (<c>Indexing:ContextEnabledByDefault</c>).
    /// </summary>
    public bool? UseCodeContext { get; private set; }

    public DateTime CreatedUtc { get; private set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; private set; } = DateTime.UtcNow;

    /// <summary>
    /// Thời điểm dọn nội dung theo chính sách lưu giữ dữ liệu (plan 018). null = nội dung còn nguyên.
    /// Chỉ <see cref="Description"/> và <see cref="Summary"/> bị xoá; tiêu đề, trạng thái, mốc thời gian và liên kết project
    /// được giữ. Request đã dọn không còn nội dung để chạy lại nên không retry/requeue được.
    /// </summary>
    public DateTime? PurgedAt { get; private set; }

    /// <summary>Worker đang giữ request (khi Running/Cancelling). null = chưa ai giữ.</summary>
    public string? LeaseOwner { get; private set; }

    /// <summary>Hết hạn thì request coi như mồ côi và bị thu hồi. Worker gia hạn định kỳ (heartbeat).</summary>
    public DateTime? LeaseExpiresUtc { get; private set; }

    /// <summary>Số lần request được nhận chạy kể từ lần Requeue thủ công gần nhất (để chặn vòng lặp mất lease vô hạn).</summary>
    public int Attempts { get; private set; }

    /// <summary>
    /// Token đồng thời lạc quan: đổi ở mỗi chuyển trạng thái. Hai bên cùng sửa một request (Worker nhận việc,
    /// API huỷ, reaper thu hồi) thì chỉ một bên thành công; bên kia nhận xung đột và phải đọc lại.
    /// Gia hạn lease KHÔNG đổi token (ghi trực tiếp cột lease) để không làm hỏng lần lưu cuối của run đang chạy.
    /// </summary>
    public Guid Version { get; private set; } = Guid.NewGuid();

    private WorkRequest() { }

    public WorkRequest(Guid id, string title, string description)
        : this(id, title, description, null, null, null) { }

    public WorkRequest(
        Guid id,
        string title,
        string description,
        string? repoUrl,
        string? branch,
        string? mode,
        string? idempotencyKey = null
    )
        : this(
            id,
            DefaultIds.TenantId,
            DefaultIds.ProjectId,
            title,
            description,
            repoUrl,
            branch,
            mode,
            idempotencyKey
        )
    {
        // Delegate initialization to the tenant-aware constructor.
    }

    public WorkRequest(
        Guid id,
        Guid tenantId,
        Guid projectId,
        string title,
        string description,
        string? repoUrl,
        string? branch,
        string? mode,
        string? idempotencyKey = null
    )
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        if (projectId == Guid.Empty)
            throw new ArgumentException("Project id must not be empty.", nameof(projectId));
        TenantId = tenantId;
        ProjectId = projectId;
        IdempotencyKey = idempotencyKey;
        CreatedUtc = DateTime.UtcNow;
        Id = id;
        Title = title;
        Description = description;
        RepoUrl = repoUrl;
        Branch = branch;
        Mode = mode;
        UpdatedUtc = DateTime.UtcNow;
    }

    /// <summary>Đặt lúc tạo request: bật/tắt ngữ cảnh mã cho riêng request này (null = theo mặc định cấu hình).</summary>
    public void SetCodeContext(bool? use) => UseCodeContext = use;

    public void MarkRunning()
    {
        EnsureFrom(WorkRequestStatus.Running, WorkRequestStatus.Queued);
        Status = WorkRequestStatus.Running;
        Attempts++;
        Touch();
    }

    /// <summary>Nhận việc kèm lease: <paramref name="leaseOwner"/> giữ request tới <paramref name="leaseExpiresUtc"/>.</summary>
    public void MarkRunning(string leaseOwner, DateTime leaseExpiresUtc)
    {
        MarkRunning();
        LeaseOwner = leaseOwner;
        LeaseExpiresUtc = leaseExpiresUtc;
    }

    public void AwaitApproval()
    {
        EnsureFrom(WorkRequestStatus.AwaitingApproval, WorkRequestStatus.Running);
        Status = WorkRequestStatus.AwaitingApproval;
        ClearLease();
        Touch();
    }

    /// <summary>After a recorded approval, enqueue a fresh outbox event. The Worker will acquire a new lease.</summary>
    public void QueueAfterApproval()
    {
        EnsureFrom(WorkRequestStatus.Queued, WorkRequestStatus.AwaitingApproval);
        Status = WorkRequestStatus.Queued;
        ClearLease();
        Touch();
    }

    public void ResumeAfterApproval()
    {
        EnsureFrom(WorkRequestStatus.Running, WorkRequestStatus.AwaitingApproval);
        Status = WorkRequestStatus.Running;
        Touch();
    }

    public void RejectApproval()
    {
        EnsureFrom(WorkRequestStatus.Cancelled, WorkRequestStatus.AwaitingApproval);
        Status = WorkRequestStatus.Cancelled;
        ClearLease();
        Touch();
    }

    public void MarkCompleted(string summary)
    {
        EnsureFrom(WorkRequestStatus.Completed, WorkRequestStatus.Running);
        Status = WorkRequestStatus.Completed;
        Summary = summary;
        ClearLease();
        Touch();
    }

    public void SetPullRequest(string url, int number, string? state)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("Pull request URL is required.", nameof(url));
        if (number <= 0)
            throw new ArgumentOutOfRangeException(nameof(number));

        PullRequestUrl = url.Trim();
        PullRequestNumber = number;
        PullRequestState = string.IsNullOrWhiteSpace(state) ? "open" : state.Trim();
        Touch();
    }

    public void UpdatePullRequestState(string state)
    {
        if (string.IsNullOrWhiteSpace(state))
            throw new ArgumentException("Pull request state is required.", nameof(state));
        PullRequestState = state.Trim();
        Touch();
    }

    public void ClearPullRequest()
    {
        PullRequestUrl = null;
        PullRequestNumber = null;
        PullRequestState = null;
        Touch();
    }

    public void MarkFailed(string reason)
    {
        EnsureFrom(WorkRequestStatus.Failed, WorkRequestStatus.Running);
        Status = WorkRequestStatus.Failed;
        Summary = reason;
        ClearLease();
        Touch();
    }

    /// <summary>Đưa về hàng đợi theo yêu cầu người dùng/vận hành (retry, replay DLQ); bắt đầu đếm lại số lần nhận chạy.</summary>
    public void Requeue()
    {
        if (PurgedAt is not null)
            throw new InvalidOperationException(
                "Cannot requeue a WorkRequest whose content was purged by the retention policy."
            );
        EnsureFromAny(
            WorkRequestStatus.Queued,
            WorkRequestStatus.Failed,
            WorkRequestStatus.Cancelled
        );
        Status = WorkRequestStatus.Queued;
        Attempts = 0;
        ClearLease();
        Touch();
    }

    /// <summary>Queued requests cancel at once; running ones go to Cancelling until the worker stops the process.</summary>
    public void RequestCancel()
    {
        EnsureFromAny(
            WorkRequestStatus.Cancelling,
            WorkRequestStatus.Queued,
            WorkRequestStatus.Running,
            WorkRequestStatus.AwaitingApproval
        );
        Status = Status is WorkRequestStatus.Queued or WorkRequestStatus.AwaitingApproval
            ? WorkRequestStatus.Cancelled
            : WorkRequestStatus.Cancelling;
        if (Status == WorkRequestStatus.Cancelled)
            ClearLease();
        Touch();
    }

    public void MarkCancelled()
    {
        EnsureFromAny(
            WorkRequestStatus.Cancelled,
            WorkRequestStatus.Cancelling,
            WorkRequestStatus.Running
        );
        Status = WorkRequestStatus.Cancelled;
        ClearLease();
        Touch();
    }

    /// <summary>
    /// Worker tắt êm: trả request Running về Queued để Worker khác nhận. Không tính là một lần chạy
    /// (Attempts giảm lại) vì không phải lỗi của request.
    /// </summary>
    public void ReleaseLease()
    {
        EnsureFrom(WorkRequestStatus.Queued, WorkRequestStatus.Running);
        Status = WorkRequestStatus.Queued;
        Attempts = Math.Max(0, Attempts - 1);
        ClearLease();
        Touch();
    }

    /// <summary>
    /// Thu hồi request mà lease đã hết hạn tại <paramref name="nowUtc"/>. Request không có lease (dữ liệu cũ) không bao giờ bị thu hồi.
    /// </summary>
    public LeaseExpiryOutcome ExpireLease(DateTime nowUtc, int maxAttempts)
    {
        if (Status is not (WorkRequestStatus.Running or WorkRequestStatus.Cancelling))
            return LeaseExpiryOutcome.NotExpired;
        if (LeaseExpiresUtc is not { } expires || expires > nowUtc)
            return LeaseExpiryOutcome.NotExpired;

        if (Status == WorkRequestStatus.Cancelling)
        {
            MarkCancelled();
            return LeaseExpiryOutcome.Cancelled;
        }

        if (Attempts >= Math.Max(1, maxAttempts))
        {
            MarkFailed(
                $"Worker mất lease {Attempts} lần (tiến trình chết hoặc mất kết nối); không thử lại tự động nữa."
            );
            return LeaseExpiryOutcome.Failed;
        }

        Status = WorkRequestStatus.Queued;
        ClearLease();
        Touch();
        return LeaseExpiryOutcome.Requeued;
    }

    /// <summary>
    /// Dọn nội dung theo chính sách lưu giữ (plan 018): chỉ request ở trạng thái cuối. Request Queued/Running/Cancelling
    /// không bao giờ bị dọn (ném <see cref="InvalidOperationException"/>). Gọi lại là no-op. Đổi <see cref="Version"/> để
    /// một thao tác retry đang đọc bản cũ bị từ chối thay vì chạy lại một request đã mất nội dung; <see cref="UpdatedUtc"/> giữ nguyên.
    /// </summary>
    /// <returns>true nếu lần gọi này thực sự đánh dấu dọn.</returns>
    public bool Purge(DateTime nowUtc)
    {
        if (!IsTerminal)
            throw new InvalidOperationException($"Cannot purge a WorkRequest in status {Status}.");
        if (PurgedAt is not null)
            return false;

        Description = string.Empty;
        PreviewPlan = null;
        IntegrationCommandsJson = null;
        Summary = null;
        PurgedAt = nowUtc;
        Version = Guid.NewGuid();
        return true;
    }

    public bool IsTerminal =>
        Status
            is WorkRequestStatus.Completed
                or WorkRequestStatus.Failed
                or WorkRequestStatus.Cancelled;

    private void EnsureFrom(WorkRequestStatus target, WorkRequestStatus required)
    {
        if (Status != required)
            throw new InvalidOperationException(
                $"Cannot transition WorkRequest from {Status} to {target}."
            );
    }

    private void EnsureFromAny(WorkRequestStatus target, params WorkRequestStatus[] allowed)
    {
        if (!allowed.Contains(Status))
            throw new InvalidOperationException(
                $"Cannot transition WorkRequest from {Status} to {target}."
            );
    }

    private void ClearLease()
    {
        LeaseOwner = null;
        LeaseExpiresUtc = null;
    }

    private void Touch()
    {
        UpdatedUtc = DateTime.UtcNow;
        Version = Guid.NewGuid();
    }
}
