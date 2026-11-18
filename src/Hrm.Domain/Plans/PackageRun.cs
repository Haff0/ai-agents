using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Plans;

/// <summary>Trạng thái bền vững của một package trong một PlanRun; cho phép tiếp tục sau khi Worker khởi động lại.</summary>
public sealed class PackageRun : Entity<Guid>, ITenantScoped
{
    public const int MaxIdLength = 64;

    public Guid TenantId { get; private set; }
    public Guid PlanRunId { get; private set; }
    public string PackageId { get; private set; } = "";
    public PackageRunState State { get; private set; }
    public int Attempts { get; private set; }
    public string? Tier { get; private set; }
    public string? Cli { get; private set; }
    public string? BranchName { get; private set; }
    public Guid? AgentRunId { get; private set; }
    public string? ResultJson { get; private set; }
    public string? ReviewOutcome { get; private set; }
    public bool Merged { get; private set; }
    public decimal CostUsd { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? StartedUtc { get; private set; }
    public DateTime? FinishedUtc { get; private set; }

    private PackageRun() { }

    public static PackageRun Create(Guid tenantId, Guid planRunId, string packageId, DateTime now)
    {
        if (tenantId == Guid.Empty || planRunId == Guid.Empty)
            throw new ArgumentException("Package run requires a tenant and a plan run.");
        if (string.IsNullOrWhiteSpace(packageId) || packageId.Length > MaxIdLength)
            throw new ArgumentException("Invalid package id.", nameof(packageId));
        return new PackageRun
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            PlanRunId = planRunId,
            PackageId = packageId,
            State = PackageRunState.Pending,
            CreatedUtc = now,
        };
    }

    /// <summary>Không bao giờ chạy lại: đã chấp nhận, đã bỏ qua hoặc đã huỷ.</summary>
    public bool IsFinal =>
        State is PackageRunState.Accepted or PackageRunState.Skipped or PackageRunState.Cancelled;

    public void Start(string? tier, string? cli, string? branch, DateTime now)
    {
        if (
            State
            is not (
                PackageRunState.Pending
                or PackageRunState.Rejected
                or PackageRunState.Failed
                or PackageRunState.Blocked
            )
        )
            throw new InvalidOperationException($"Cannot start a package in state {State}.");
        State = PackageRunState.Running;
        Attempts++;
        Tier = tier;
        Cli = cli;
        BranchName = branch;
        StartedUtc = now;
        FinishedUtc = null;
    }

    public void Finish(
        PackageRunState outcome,
        Guid? agentRunId,
        string? resultJson,
        string? reviewOutcome,
        decimal costUsd,
        DateTime now
    )
    {
        if (State != PackageRunState.Running)
            throw new InvalidOperationException($"Cannot finish a package in state {State}.");
        if (outcome is PackageRunState.Pending or PackageRunState.Running)
            throw new ArgumentException("Outcome must be a final state.", nameof(outcome));
        if (costUsd < 0)
            throw new ArgumentOutOfRangeException(nameof(costUsd));
        State = outcome;
        AgentRunId = agentRunId ?? AgentRunId;
        ResultJson = resultJson;
        ReviewOutcome = reviewOutcome;
        CostUsd += costUsd;
        FinishedUtc = now;
    }

    public void MarkMerged()
    {
        if (State != PackageRunState.Accepted)
            throw new InvalidOperationException("Only an accepted package can be merged.");
        Merged = true;
    }

    /// <summary>Đưa package chưa xong về hàng chờ (thử lại hoặc khôi phục sau khi Worker chết giữa chừng).</summary>
    public void Requeue()
    {
        if (State is PackageRunState.Accepted or PackageRunState.Skipped)
            throw new InvalidOperationException("A finished package cannot be requeued.");
        State = PackageRunState.Pending;
        FinishedUtc = null;
    }

    /// <summary>Package chưa từng chạy mà có kết quả cuối (vd. bị chặn vì phụ thuộc hỏng, bị huỷ trước khi bắt đầu).</summary>
    public void Resolve(PackageRunState outcome, string? reviewOutcome, DateTime now)
    {
        if (State != PackageRunState.Pending)
            throw new InvalidOperationException($"Cannot resolve a package in state {State}.");
        if (
            outcome
            is PackageRunState.Pending
                or PackageRunState.Running
                or PackageRunState.Accepted
        )
            throw new ArgumentException(
                "Outcome must be a terminal non-accepted state.",
                nameof(outcome)
            );
        State = outcome;
        ReviewOutcome = reviewOutcome;
        FinishedUtc = now;
    }

    /// <summary>
    /// Sau khi một DAG chia lại được duyệt: package chưa xong quay về hàng chờ. Package có định nghĩa đổi bắt đầu lại từ 0 lượt
    /// (chi phí đã tiêu vẫn giữ); package không đổi giữ số lượt để giới hạn thử lại vẫn có tác dụng.
    /// </summary>
    public void ResetForReplan(bool definitionChanged)
    {
        if (State is PackageRunState.Accepted or PackageRunState.Skipped)
            throw new InvalidOperationException("A finished package cannot be reset by a replan.");
        State = PackageRunState.Pending;
        FinishedUtc = null;
        if (definitionChanged)
            Attempts = 0;
    }

    public void Skip(DateTime now)
    {
        if (State is PackageRunState.Accepted or PackageRunState.Running)
            throw new InvalidOperationException($"Cannot skip a package in state {State}.");
        State = PackageRunState.Skipped;
        FinishedUtc = now;
    }

    public void Cancel(DateTime now)
    {
        if (IsFinal)
            return;
        State = PackageRunState.Cancelled;
        FinishedUtc = now;
    }
}
