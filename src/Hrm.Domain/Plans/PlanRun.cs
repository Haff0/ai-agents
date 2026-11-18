using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Plans;

/// <summary>
/// Một lần điều phối bền vững của một plan (plan 055): máy trạng thái, ngân sách cứng, snapshot DAG được duyệt và lease
/// để chỉ một Worker chạy tại một thời điểm. <see cref="AnchorWorkRequestId"/> là WorkRequest neo mà ledger chi phí,
/// hạn mức và báo cáo dispatch (plan 003) gắn vào.
/// </summary>
public sealed class PlanRun : Entity<Guid>, ITenantScoped
{
    public const int MaxPlanIdLength = 128;
    public const int MaxActorLength = 200;
    public const int MaxReasonLength = 500;

    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid AnchorWorkRequestId { get; private set; }
    public string PlanId { get; private set; } = "";
    public PlanSourceKind SourceKind { get; private set; }
    public string SourceHash { get; private set; } = "";
    public string? SourceRef { get; private set; }
    public string BaseBranch { get; private set; } = "";
    public PlanRunState State { get; private set; }
    public int DagVersion { get; private set; }
    public string? ApprovedSnapshotHash { get; private set; }
    public string? ApprovedBy { get; private set; }
    public string CreatedBy { get; private set; } = "";
    public decimal BudgetUsd { get; private set; }
    public int MaxRuns { get; private set; }
    public decimal CostUsd { get; private set; }
    public string? PauseReason { get; private set; }
    public string? PullRequestUrl { get; private set; }
    public int ReplanCount { get; private set; }

    /// <summary>alias -> URL repo của các package có <c>repo_alias</c> (JSON); null = chỉ repo chính của project.</summary>
    public string? ReposJson { get; private set; }

    /// <summary>alias ("" = repo chính) -> URL PR đã mở (JSON); <see cref="PullRequestUrl"/> là PR đầu tiên.</summary>
    public string? PullRequestsJson { get; private set; }

    public string? LeaseOwner { get; private set; }
    public DateTime? LeaseExpiresUtc { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public Guid Version { get; private set; } = Guid.NewGuid();

    private PlanRun() { }

    public static PlanRun Create(
        Guid tenantId,
        Guid projectId,
        string planId,
        PlanSourceKind sourceKind,
        string sourceHash,
        string? sourceRef,
        string baseBranch,
        string createdBy,
        decimal budgetUsd,
        int maxRuns,
        DateTime now
    )
    {
        if (tenantId == Guid.Empty || projectId == Guid.Empty)
            throw new ArgumentException("Plan run requires a tenant and a project.");
        if (string.IsNullOrWhiteSpace(planId) || planId.Length > MaxPlanIdLength)
            throw new ArgumentException("Invalid plan id.", nameof(planId));
        if (string.IsNullOrWhiteSpace(sourceHash))
            throw new ArgumentException("Source hash is required.", nameof(sourceHash));
        if (string.IsNullOrWhiteSpace(baseBranch))
            throw new ArgumentException("Base branch is required.", nameof(baseBranch));
        if (string.IsNullOrWhiteSpace(createdBy) || createdBy.Length > MaxActorLength)
            throw new ArgumentException("Invalid creator.", nameof(createdBy));
        // Không có mặc định "không giới hạn": hạn mức cứng là bắt buộc.
        if (budgetUsd <= 0)
            throw new ArgumentOutOfRangeException(nameof(budgetUsd), "Budget must be positive.");
        if (maxRuns <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxRuns), "Run limit must be positive.");
        var id = Guid.NewGuid();
        return new PlanRun
        {
            Id = id,
            TenantId = tenantId,
            ProjectId = projectId,
            AnchorWorkRequestId = id,
            PlanId = planId,
            SourceKind = sourceKind,
            SourceHash = sourceHash,
            SourceRef = sourceRef,
            BaseBranch = baseBranch,
            State = PlanRunState.Draft,
            CreatedBy = createdBy,
            BudgetUsd = budgetUsd,
            MaxRuns = maxRuns,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
    }

    public bool IsTerminal => PlanRunStates.IsTerminal(State);
    public bool CanEditDag => State is PlanRunState.Draft or PlanRunState.AwaitingApproval;

    /// <summary>Đặt phiên bản DAG hiện hành. Sửa sau khi đã gửi duyệt huỷ duyệt cũ và đưa về Draft.</summary>
    public void SetDagVersion(int version, DateTime now)
    {
        if (!CanEditDag)
            throw new InvalidOperationException($"Cannot change the DAG in state {State}.");
        if (version != DagVersion + 1)
            throw new ArgumentException("DAG versions are sequential.", nameof(version));
        DagVersion = version;
        ApprovedSnapshotHash = null;
        ApprovedBy = null;
        if (State == PlanRunState.AwaitingApproval)
            To(PlanRunState.Draft, now);
        else
            Touch(now);
    }

    public void SubmitForApproval(DateTime now)
    {
        if (DagVersion < 1)
            throw new InvalidOperationException("A DAG is required before approval.");
        To(PlanRunState.AwaitingApproval, now);
    }

    /// <summary>Duyệt đúng snapshot; người duyệt phải khác người tạo.</summary>
    public void Approve(string approver, string snapshotHash, string currentHash, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(approver) || approver.Length > MaxActorLength)
            throw new ArgumentException("Invalid approver.", nameof(approver));
        if (string.Equals(approver, CreatedBy, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The creator cannot approve their own plan run.");
        if (!string.Equals(snapshotHash, currentHash, StringComparison.Ordinal))
            throw new InvalidOperationException("Snapshot hash does not match the current DAG.");
        To(PlanRunState.Approved, now);
        ApprovedSnapshotHash = snapshotHash;
        ApprovedBy = approver;
    }

    public void Reject(DateTime now)
    {
        To(PlanRunState.Draft, now);
        ApprovedSnapshotHash = null;
        ApprovedBy = null;
    }

    public void Start(string currentHash, DateTime now)
    {
        if (
            State != PlanRunState.Approved
            || ApprovedSnapshotHash is null
            || !string.Equals(ApprovedSnapshotHash, currentHash, StringComparison.Ordinal)
        )
            throw new InvalidOperationException("The approved snapshot is not the one being run.");
        To(PlanRunState.Running, now);
    }

    public void Pause(string reason, DateTime now)
    {
        To(PlanRunState.Paused, now);
        PauseReason = Trim(reason);
    }

    public void Resume(DateTime now)
    {
        To(PlanRunState.Running, now);
        PauseReason = null;
    }

    /// <summary>Chia lại: phiên bản DAG mới cần duyệt lại; chỉ từ Running/Paused.</summary>
    public void BeginReplan(int newVersion, DateTime now)
    {
        if (State is not (PlanRunState.Running or PlanRunState.Paused))
            throw new InvalidOperationException($"Cannot replan in state {State}.");
        if (newVersion != DagVersion + 1)
            throw new ArgumentException("DAG versions are sequential.", nameof(newVersion));
        To(PlanRunState.AwaitingApproval, now);
        DagVersion = newVersion;
        ApprovedSnapshotHash = null;
        ApprovedBy = null;
        ReplanCount++;
    }

    public void BeginIntegration(DateTime now) => To(PlanRunState.Integrating, now);

    public void Complete(string? pullRequestUrl, DateTime now)
    {
        To(PlanRunState.Completed, now);
        PullRequestUrl = pullRequestUrl ?? PullRequestUrl;
        ReleaseLease();
    }

    public void Fail(string reason, DateTime now)
    {
        To(PlanRunState.Failed, now);
        PauseReason = Trim(reason);
        ReleaseLease();
    }

    public void Cancel(DateTime now)
    {
        To(PlanRunState.Cancelled, now);
        ReleaseLease();
    }

    /// <summary>Khai báo repo đích (chỉ khi mới tạo, trước khi có DAG).</summary>
    public void SetRepos(string? reposJson)
    {
        if (DagVersion != 0)
            throw new InvalidOperationException(
                "Repositories can only be set before the first DAG."
            );
        if (reposJson is { Length: > 4000 })
            throw new ArgumentException("Repository list is too large.", nameof(reposJson));
        ReposJson = reposJson;
    }

    public void SetPullRequests(string json, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 4000)
            throw new ArgumentException("Invalid pull request list.", nameof(json));
        PullRequestsJson = json;
        Touch(now);
    }

    /// <summary>Ghi nhận một lần thử việc phụ (vd. mở PR) để thay đổi mốc cập nhật phục vụ giãn cách thử lại.</summary>
    public void MarkAttempt(DateTime now) => Touch(now);

    public void SetPullRequest(string url, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 500)
            throw new ArgumentException("Invalid pull request URL.", nameof(url));
        if (PullRequestUrl is not null)
            throw new InvalidOperationException("A pull request is already linked.");
        PullRequestUrl = url;
        Touch(now);
    }

    public bool HasBudgetFor(decimal estimatedUsd) => CostUsd + estimatedUsd <= BudgetUsd;

    /// <summary>Đồng bộ chi phí thật từ ledger (tổng chi phí AgentRun của WorkRequest neo); chỉ tăng, không giảm.</summary>
    public void SyncCost(decimal ledgerTotalUsd, DateTime now)
    {
        if (ledgerTotalUsd < 0)
            throw new ArgumentOutOfRangeException(nameof(ledgerTotalUsd));
        if (ledgerTotalUsd <= CostUsd)
            return;
        CostUsd = ledgerTotalUsd;
        Touch(now);
    }

    public void AddCost(decimal usd, DateTime now)
    {
        if (usd < 0)
            throw new ArgumentOutOfRangeException(nameof(usd));
        CostUsd += usd;
        Touch(now);
    }

    public bool LeaseHeldBy(string owner, DateTime now) =>
        LeaseOwner == owner && LeaseExpiresUtc is { } until && until > now;

    /// <summary>true nếu giành được (hoặc gia hạn) lease; false khi Worker khác còn giữ.</summary>
    public bool TryAcquireLease(string owner, TimeSpan duration, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(owner))
            throw new ArgumentException("Lease owner is required.", nameof(owner));
        if (duration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration));
        if (LeaseOwner is not null && LeaseOwner != owner && LeaseExpiresUtc > now)
            return false;
        LeaseOwner = owner;
        LeaseExpiresUtc = now + duration;
        Version = Guid.NewGuid();
        return true;
    }

    public void ReleaseLease()
    {
        LeaseOwner = null;
        LeaseExpiresUtc = null;
        Version = Guid.NewGuid();
    }

    private void To(PlanRunState next, DateTime now)
    {
        if (!PlanRunStates.CanTransition(State, next))
            throw new InvalidOperationException($"Invalid plan run transition {State} -> {next}.");
        State = next;
        Touch(now);
    }

    private void Touch(DateTime now)
    {
        UpdatedUtc = now;
        Version = Guid.NewGuid();
    }

    private static string Trim(string reason) =>
        reason.Length <= MaxReasonLength ? reason : reason[..MaxReasonLength];
}
