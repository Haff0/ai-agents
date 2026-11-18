using Hrm.Application.Abstractions.Routing;
using Hrm.Domain.Cost;

namespace Hrm.Application.Abstractions.Cost;

/// <summary>Giá trị của <c>AgentRun.UsageSource</c>.</summary>
public static class UsageSources
{
    /// <summary>CLI tự báo usage trong đầu ra (đáng tin nhất).</summary>
    public const string Cli = "cli";

    /// <summary>Agent tự khai trong result.json (<c>usage.input_tokens</c>): chỉ dùng khi CLI không báo.</summary>
    public const string Result = "result";

    /// <summary>Ước tính theo độ dài prompt/đầu ra.</summary>
    public const string Estimated = "estimated";

    /// <summary>Không biết gì (run chưa chạy được CLI).</summary>
    public const string None = "none";
}

/// <summary>Usage mà một CLI báo trong đầu ra. Trường nào CLI không nêu thì để null.</summary>
/// <param name="InputTokens">Tổng token đầu vào (đã cộng token cache nếu CLI tách riêng).</param>
/// <param name="CostUsd">Chi phí do chính CLI báo (vd. <c>total_cost_usd</c> của Claude Code), nếu có.</param>
/// <param name="Model">Model mà CLI báo đã thực sự dùng, nếu có.</param>
/// <param name="TotalOnly">CLI chỉ báo tổng token (không tách vào/ra): số đó nằm ở <paramref name="InputTokens"/>.</param>
public sealed record UsageReport(
    long? InputTokens,
    long? OutputTokens,
    decimal? CostUsd = null,
    string? Model = null,
    bool TotalOnly = false
);

/// <summary>Trích usage từ đầu ra của một CLI cụ thể (mỗi adapter một parser). Thuần, không I/O, không ném lỗi với đầu ra lạ.</summary>
public interface IUsageParser
{
    /// <summary>Khoá CLI (khớp <c>IAiCliAdapter.Name</c>).</summary>
    string Cli { get; }

    /// <returns>null khi đầu ra không chứa usage nhận ra được.</returns>
    UsageReport? Parse(string stdout, string stderr);
}

/// <summary>Cơ sở của một con số chi phí.</summary>
public enum CostBasis
{
    /// <summary>Tính được từ token x đơn giá (hoặc CLI báo thẳng).</summary>
    Priced,

    /// <summary>Model không có trong bảng giá: chi phí null.</summary>
    UnknownModel,

    /// <summary>CLI tính theo gói thuê bao: không tính tiền theo token (chi phí null, vẫn đếm run).</summary>
    Subscription,

    /// <summary>Không có token để tính.</summary>
    NoUsage,
}

public sealed record CostResult(decimal? CostUsd, CostBasis Basis, string? Note)
{
    public static CostResult Priced(decimal usd) => new(usd, CostBasis.Priced, null);
}

public interface ICostCalculator
{
    /// <summary>
    /// Chi phí USD của một lượt dùng. Model lạ (không có giá) → <c>CostUsd = null</c>, <see cref="CostBasis.UnknownModel"/> và ghi cảnh báo.
    /// Làm tròn 6 chữ số thập phân, nửa làm tròn lên (không dùng làm tròn kiểu ngân hàng).
    /// </summary>
    CostResult Calculate(string cli, string model, long? inputTokens, long? outputTokens);

    /// <summary>Ước tính TRƯỚC khi chạy, theo lượng token điển hình của tier. Luôn trả số (model lạ → <c>FallbackEstimateUsd</c>).</summary>
    decimal EstimateRun(string cli, string model, ModelTier tier);

    /// <summary>Cách tính tiền của CLI này (cấu hình <c>Pricing:Billing</c>).</summary>
    CliBilling BillingOf(string cli);

    /// <summary>Model có trong bảng giá không.</summary>
    bool IsPriced(string model);
}

/// <summary>Kết quả cuối cùng ghi lên AgentRun.</summary>
public sealed record RunCostOutcome(
    long? InputTokens,
    long? OutputTokens,
    decimal? CostUsd,
    string Source,
    string? Note,
    CostBasis Basis,
    string? ReportedModel = null
);

/// <summary>Chỗ đặt trước (đã giữ) trên các ngân sách áp dụng cho một run. Settle đúng một lần.</summary>
public sealed class BudgetReservation
{
    private readonly List<BudgetClaim> _claims;

    public BudgetReservation(
        IEnumerable<BudgetClaim> claims,
        decimal estimateUsd,
        CliBilling billing
    )
    {
        _claims = claims.ToList();
        EstimateUsd = estimateUsd;
        Billing = billing;
    }

    public IReadOnlyList<BudgetClaim> Claims => _claims;
    public decimal EstimateUsd { get; }
    public CliBilling Billing { get; }

    /// <summary>true khi đã chốt hoặc đã trả lại.</summary>
    private int _closed;
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    public void Close() => Interlocked.Exchange(ref _closed, 1);

    public bool TryClose() => Interlocked.Exchange(ref _closed, 1) == 0;
}

/// <summary>Một mục đã giữ chỗ trên một ngân sách cụ thể.</summary>
public sealed record BudgetClaim(BudgetTarget Target, decimal ReservedUsd);

/// <summary>Định danh một bộ đếm ngân sách cùng trần hiệu lực lúc kiểm tra.</summary>
public sealed record BudgetTarget(
    Guid TenantId,
    Guid ProjectId,
    BudgetScope Scope,
    string ScopeKey,
    decimal? LimitUsd,
    int? LimitRuns,
    DateTime? PeriodStartUtc = null,
    DateTime? PeriodEndUtc = null
);

/// <summary>Trạng thái một ngân sách sau khi đặt chỗ (hoặc khi bị từ chối).</summary>
public sealed record BudgetSnapshot(
    BudgetScope Scope,
    string ScopeKey,
    bool Reserved,
    decimal? LimitUsd,
    decimal SpentUsd,
    decimal ReservedUsd,
    int Runs,
    int? LimitRuns,
    bool Approved,
    string? BlockedReason
);

/// <summary>Vì sao một run bị chặn (<c>BudgetExceeded</c>).</summary>
public sealed record BudgetBlock(BudgetSnapshot Budget, decimal EstimateUsd, string Message);

public sealed record BudgetDecision(
    bool Allowed,
    BudgetReservation? Reservation,
    BudgetBlock? Block
)
{
    public static BudgetDecision AllowedWithoutBudget { get; } = new(true, null, null);
}

/// <summary>Thông tin của run sắp chạy, đủ để xác định các ngân sách áp dụng.</summary>
public sealed record BudgetRunContext(
    Guid TenantId,
    Guid ProjectId,
    Guid WorkRequestId,
    string? PlanId,
    string Cli,
    string Model,
    ModelTier Tier,
    int? ReservationMinutes = null,
    Guid? ReviewRoundId = null
);

/// <summary>
/// Cổng ngân sách (plan 007): giữ chỗ nguyên tử trên mọi ngân sách áp dụng trước khi chạy, chốt khi xong.
/// Mọi lỗi hạ tầng (DB) làm run dừng với lý do rõ ràng thay vì chạy không kiểm soát (fail-closed).
/// </summary>
public interface IBudgetGuard
{
    /// <summary>Giữ chỗ. Không giữ được ở BẤT KỲ ngân sách nào thì không giữ gì cả và trả <see cref="BudgetBlock"/>.</summary>
    Task<BudgetDecision> ReserveAsync(BudgetRunContext context, CancellationToken ct);

    /// <summary>
    /// Chốt run đã chạy: cộng chi phí thực vào sổ và bỏ phần giữ chỗ. Idempotent (đã đóng thì bỏ qua).
    /// <paramref name="outcome"/> null = run chưa từng chạy CLI → trả lại chỗ, không tính gì.
    /// </summary>
    Task SettleAsync(BudgetReservation reservation, RunCostOutcome? outcome, CancellationToken ct);
}

/// <summary>Lưu trữ bộ đếm ngân sách. Mỗi thao tác tự nguyên tử; không dùng chung transaction với bên gọi.</summary>
public interface IBudgetStore
{
    /// <summary>
    /// Lấy/tạo bộ đếm rồi đặt chỗ nguyên tử (thử lại khi tranh chấp). Từ chối thì không đổi gì.
    /// Bộ đếm mới được khởi tạo <c>SpentUsd</c> từ tổng chi phí AgentRun đã có trong kỳ (nguồn sự thật), nên bật trần giữa chừng vẫn đúng.
    /// </summary>
    Task<BudgetSnapshot> TryReserveAsync(
        BudgetTarget target,
        decimal estimateUsd,
        DateTime nowUtc,
        TimeSpan ttl,
        bool bypassLimits,
        CancellationToken ct
    );

    Task SettleAsync(
        BudgetTarget target,
        decimal reservedUsd,
        decimal actualUsd,
        DateTime nowUtc,
        CancellationToken ct
    );

    Task ReleaseAsync(
        BudgetTarget target,
        decimal reservedUsd,
        DateTime nowUtc,
        CancellationToken ct
    );

    /// <summary>Duyệt cho một request chạy dù vượt ngân sách. Tạo bộ đếm phạm vi Request nếu chưa có.</summary>
    Task ApproveRequestAsync(
        Guid tenantId,
        Guid projectId,
        Guid workRequestId,
        string approvedBy,
        string? reason,
        DateTime nowUtc,
        CancellationToken ct
    );

    /// <summary>Các bộ đếm của một request (Request/Plan) để hiển thị.</summary>
    Task<IReadOnlyList<BudgetSnapshot>> ListForRequestAsync(
        Guid workRequestId,
        CancellationToken ct
    );
}

/// <summary>Ngân sách không còn chỗ cho một run (đã được chuyển thành lỗi nghiệp vụ <c>BudgetExceeded</c>).</summary>
public sealed class BudgetExceededException : Exception
{
    public const string Code = "BudgetExceeded";

    public BudgetBlock Block { get; }

    public BudgetExceededException(BudgetBlock block)
        : base($"{Code}: {block.Message}") => Block = block;
}
