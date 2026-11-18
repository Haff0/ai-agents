using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Cost;

/// <summary>Phạm vi một ngân sách (plan 007). Mỗi phạm vi + khoá phạm vi là đúng một bộ đếm.</summary>
public enum BudgetScope
{
    /// <summary>Tổng chi phí mọi run của một WorkRequest (kể cả retry, leo tier). Khoá = Id WorkRequest.</summary>
    Request = 0,

    /// <summary>Tổng chi phí mọi run của một plan/lần điều phối (plan 003). Khoá = PlanId.</summary>
    Plan = 1,

    /// <summary>Tổng chi phí trong một ngày UTC của một project. Khoá = <c>yyyy-MM-dd</c>.</summary>
    Day = 2,

    /// <summary>Tổng chi phí trong một tháng UTC của một project (<c>quota.monthlyBudgetUsd</c>, plan 015). Khoá = <c>yyyy-MM</c>.</summary>
    Month = 3,

    /// <summary>Immutable scheduled request cap; cannot be approved or bypassed.</summary>
    ScheduledRequest = 4,

    /// <summary>Schedule allocation month (UTC firing admission month), shared across requests.</summary>
    ScheduleMonth = 5,

    /// <summary>Immutable review round allocation; no request approval can bypass it.</summary>
    ReviewRound = 6,
}

/// <summary>Kết quả đặt chỗ ngân sách. Khi không đặt chỗ được, bộ đếm KHÔNG bị thay đổi.</summary>
public sealed record BudgetReserveResult(
    bool Reserved,
    decimal SpentUsd,
    decimal ReservedUsd,
    decimal? LimitUsd,
    int Runs,
    int? LimitRuns,
    bool Approved,
    string? BlockedReason
);

/// <summary>
/// Bộ đếm ngân sách (plan 007). <c>SpentUsd</c> là chi phí thực đã chốt, <c>ReservedUsd</c> là phần ước tính của các run đang chạy.
/// Một run chỉ được nhận khi <c>Spent + Reserved + ước tính &lt;= Limit</c>; đặt chỗ ghi nguyên tử nhờ <see cref="Version"/>
/// (token đồng thời lạc quan) nên nhiều Worker chạy song song không cùng "lọt" qua một ngưỡng.
/// </summary>
public sealed class Budget : Entity<Guid>, ITenantScoped
{
    public const int MaxScopeKeyLength = 128;
    public const int MaxApprovedByLength = 128;
    public const int MaxReasonLength = 500;

    public Guid TenantId { get; private set; } = DefaultIds.TenantId;
    public Guid ProjectId { get; private set; } = DefaultIds.ProjectId;
    public BudgetScope Scope { get; private set; }
    public string ScopeKey { get; private set; } = string.Empty;

    /// <summary>Kỳ áp dụng (chỉ với Day/Month). Chỉ để tra cứu; khoá phạm vi đã xác định kỳ.</summary>
    public DateTime? PeriodStartUtc { get; private set; }
    public DateTime? PeriodEndUtc { get; private set; }

    /// <summary>Trần USD hiệu lực ở lần đặt chỗ gần nhất (chép từ cấu hình/project). null = không giới hạn.</summary>
    public decimal? LimitUsd { get; private set; }

    /// <summary>Trần số run (gói thuê bao không tính theo token chỉ đếm run). null = không giới hạn.</summary>
    public int? LimitRuns { get; private set; }

    public decimal SpentUsd { get; private set; }
    public decimal ReservedUsd { get; private set; }

    /// <summary>Số run đã được nhận trong phạm vi này (đặt chỗ thành công).</summary>
    public int Runs { get; private set; }

    /// <summary>
    /// Phần đặt chỗ còn hiệu lực đến lúc này. Worker chết giữa chừng thì phần đặt chỗ mồ côi tự hết hạn (không treo mãi).
    /// </summary>
    public DateTime? ReservedUntilUtc { get; private set; }

    /// <summary>Người có thẩm quyền đã duyệt cho phép request vượt ngân sách (chỉ phạm vi Request).</summary>
    public DateTime? ApprovedUtc { get; private set; }
    public string? ApprovedBy { get; private set; }
    public string? ApprovalReason { get; private set; }

    public Guid Version { get; private set; } = Guid.NewGuid();
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }

    private Budget() { }

    public static Budget Create(
        Guid tenantId,
        Guid projectId,
        BudgetScope scope,
        string scopeKey,
        DateTime nowUtc,
        DateTime? periodStartUtc = null,
        DateTime? periodEndUtc = null,
        Guid? id = null,
        decimal initialSpentUsd = 0m,
        int initialRuns = 0
    )
    {
        if (initialSpentUsd < 0)
            throw new ArgumentOutOfRangeException(nameof(initialSpentUsd));
        if (initialRuns < 0)
            throw new ArgumentOutOfRangeException(nameof(initialRuns));
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        if (projectId == Guid.Empty)
            throw new ArgumentException("Project id must not be empty.", nameof(projectId));
        if (string.IsNullOrWhiteSpace(scopeKey) || scopeKey.Length > MaxScopeKeyLength)
            throw new ArgumentException(
                $"Scope key must be 1-{MaxScopeKeyLength} characters.",
                nameof(scopeKey)
            );
        if (!Enum.IsDefined(scope))
            throw new ArgumentOutOfRangeException(nameof(scope));

        return new Budget
        {
            Id = id ?? Guid.NewGuid(),
            TenantId = tenantId,
            ProjectId = projectId,
            Scope = scope,
            ScopeKey = scopeKey,
            PeriodStartUtc = periodStartUtc,
            PeriodEndUtc = periodEndUtc,
            SpentUsd = initialSpentUsd,
            Runs = initialRuns,
            CreatedUtc = nowUtc,
            UpdatedUtc = nowUtc,
        };
    }

    public bool IsApproved => ApprovedUtc is not null;

    /// <summary>
    /// Đặt chỗ <paramref name="estimateUsd"/> cho một run mới. <paramref name="limitUsd"/>/<paramref name="limitRuns"/> là trần hiệu lực lúc này
    /// (cấu hình có thể đổi giữa hai lần gọi). Đã được duyệt (<see cref="IsApproved"/>) hoặc <paramref name="bypassLimits"/>
    /// (request đã được duyệt ở bộ đếm phạm vi Request) thì bỏ qua trần nhưng vẫn ghi sổ.
    /// </summary>
    public BudgetReserveResult TryReserve(
        decimal estimateUsd,
        decimal? limitUsd,
        int? limitRuns,
        DateTime nowUtc,
        TimeSpan reservationTtl,
        bool bypassLimits = false
    )
    {
        if (estimateUsd < 0)
            throw new ArgumentOutOfRangeException(nameof(estimateUsd));

        ExpireStaleReservation(nowUtc);

        if (
            Scope
                is BudgetScope.ScheduledRequest
                    or BudgetScope.ScheduleMonth
                    or BudgetScope.ReviewRound
            || !IsApproved && !bypassLimits
        )
        {
            if (limitUsd is { } cap && SpentUsd + ReservedUsd + estimateUsd > cap)
                return Snapshot(
                    false,
                    limitUsd,
                    limitRuns,
                    $"{Scope} budget {ScopeKey}: spent {SpentUsd:0.####} + in-flight {ReservedUsd:0.####} + estimate {estimateUsd:0.####} USD exceeds the limit of {cap:0.####} USD."
                );

            if (limitRuns is { } runCap && Runs + 1 > runCap)
                return Snapshot(
                    false,
                    limitUsd,
                    limitRuns,
                    $"{Scope} budget {ScopeKey}: {Runs} run(s) already used of the limit of {runCap}."
                );
        }

        LimitUsd = limitUsd;
        LimitRuns = limitRuns;
        ReservedUsd += estimateUsd;
        Runs++;
        var until = nowUtc + reservationTtl;
        // Another invocation must not shorten a live candidate group's admission lease.
        ReservedUntilUtc = ReservedUntilUtc is { } previous && previous > until ? previous : until;
        Touch(nowUtc);
        return Snapshot(true, limitUsd, limitRuns, null);
    }

    /// <summary>
    /// Chốt run: bỏ phần đặt chỗ <paramref name="reservedUsd"/> và cộng chi phí thực <paramref name="actualUsd"/> vào <see cref="SpentUsd"/>.
    /// Chi phí thực vượt trần là có thể (ước tính thấp): lần đặt chỗ kế tiếp sẽ thấy và chặn.
    /// </summary>
    public void Settle(decimal reservedUsd, decimal actualUsd, DateTime nowUtc)
    {
        if (reservedUsd < 0)
            throw new ArgumentOutOfRangeException(nameof(reservedUsd));
        if (actualUsd < 0)
            throw new ArgumentOutOfRangeException(nameof(actualUsd));

        ReservedUsd = Math.Max(0m, ReservedUsd - reservedUsd);
        SpentUsd += actualUsd;
        if (ReservedUsd == 0m)
            ReservedUntilUtc = null;
        Touch(nowUtc);
    }

    /// <summary>Huỷ đặt chỗ của run chưa từng chạy (không tốn gì): trả lại cả chỗ lẫn số run.</summary>
    public void Release(decimal reservedUsd, DateTime nowUtc)
    {
        if (reservedUsd < 0)
            throw new ArgumentOutOfRangeException(nameof(reservedUsd));

        ReservedUsd = Math.Max(0m, ReservedUsd - reservedUsd);
        Runs = Math.Max(0, Runs - 1);
        if (ReservedUsd == 0m)
            ReservedUntilUtc = null;
        Touch(nowUtc);
    }

    /// <summary>Người có thẩm quyền cho phép request này chạy dù vượt ngân sách (idempotent: duyệt lại giữ lần duyệt đầu).</summary>
    public void Approve(string approvedBy, string? reason, DateTime nowUtc)
    {
        if (
            Scope
            is BudgetScope.ScheduledRequest
                or BudgetScope.ScheduleMonth
                or BudgetScope.ReviewRound
        )
            throw new InvalidOperationException(
                "Scheduled budget caps cannot be approved or bypassed."
            );
        if (string.IsNullOrWhiteSpace(approvedBy))
            throw new ArgumentException("Approver is required.", nameof(approvedBy));
        if (IsApproved)
            return;

        ApprovedUtc = nowUtc;
        ApprovedBy =
            approvedBy.Length > MaxApprovedByLength
                ? approvedBy[..MaxApprovedByLength]
                : approvedBy;
        ApprovalReason = reason is { Length: > MaxReasonLength }
            ? reason[..MaxReasonLength]
            : reason;
        Touch(nowUtc);
    }

    private void ExpireStaleReservation(DateTime nowUtc)
    {
        if (ReservedUsd > 0m && ReservedUntilUtc is { } until && until < nowUtc)
            ReservedUsd = 0m;
    }

    private BudgetReserveResult Snapshot(
        bool reserved,
        decimal? limitUsd,
        int? limitRuns,
        string? blockedReason
    ) => new(reserved, SpentUsd, ReservedUsd, limitUsd, Runs, limitRuns, IsApproved, blockedReason);

    private void Touch(DateTime nowUtc)
    {
        UpdatedUtc = nowUtc;
        Version = Guid.NewGuid();
    }
}
