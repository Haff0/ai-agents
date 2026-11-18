using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Abstractions.Cost;

/// <summary>Cách tính tiền của một AI CLI (đặt theo CLI vì phụ thuộc thông tin xác thực, không phụ thuộc model).</summary>
public enum CliBilling
{
    /// <summary>API key: tiền = token x đơn giá model (mặc định).</summary>
    PerToken = 0,

    /// <summary>Gói thuê bao (đăng nhập OAuth): không tính tiền theo token; chỉ ghi token và đếm số run.</summary>
    Subscription = 1,
}

/// <summary>Đơn giá USD cho 1 triệu token của một model.</summary>
public sealed class ModelPrice
{
    public decimal InputPer1M { get; set; }
    public decimal OutputPer1M { get; set; }
}

/// <summary>
/// Bảng giá model (<c>Pricing</c>). Nguồn mô tả: <c>director/model-registry.md</c>; khi đổi giá hãy sửa cả cấu hình lẫn bảng đó
/// và cập nhật <see cref="UpdatedOn"/> (cảnh báo khi quá <see cref="StaleAfterDays"/> ngày).
/// </summary>
public sealed class PricingOptions
{
    public const string SectionName = "Pricing";

    /// <summary>Ngày (<c>yyyy-MM-dd</c>) bảng giá được rà soát lần cuối.</summary>
    public string UpdatedOn { get; set; } = "2026-10-06";

    public int StaleAfterDays { get; set; } = 180;

    /// <summary>Đơn giá theo model id. Tên model có hậu tố ngày (<c>claude-sonnet-5-5-20261001</c>) khớp theo tiền tố.</summary>
    public Dictionary<string, ModelPrice> Models { get; set; } =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["claude-haiku-5-5"] = new() { InputPer1M = 0.10m, OutputPer1M = 0.50m },
            ["claude-sonnet-5-5"] = new() { InputPer1M = 2.00m, OutputPer1M = 10.00m },
            ["claude-opus-5-5"] = new() { InputPer1M = 4.00m, OutputPer1M = 20.00m },
            ["claude-fable-5-1"] = new() { InputPer1M = 10.00m, OutputPer1M = 50.00m },
        };

    /// <summary>Cách tính tiền theo CLI (<c>claude</c>, <c>codex</c>, ...). CLI không có mặt = <see cref="CliBilling.PerToken"/>.</summary>
    public Dictionary<string, CliBilling> Billing { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Lượng token điển hình của một run theo tier, để ước tính chi phí TRƯỚC khi chạy (đặt chỗ ngân sách).</summary>
public sealed class TierEstimate
{
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
}

/// <summary>Trần mặc định toàn hệ thống. null = không giới hạn (mặc định để không chặn nhầm khi chưa cấu hình).</summary>
public sealed class BudgetLimitsOptions
{
    /// <summary>Tổng USD tối đa cho một WorkRequest (mọi lần chạy, retry, leo tier).</summary>
    public decimal? PerRequestUsd { get; set; }

    /// <summary>Tổng USD tối đa cho một plan/lần điều phối (cần PlanId — plan 003).</summary>
    public decimal? PerPlanUsd { get; set; }

    /// <summary>Tổng USD tối đa mỗi project trong một ngày UTC.</summary>
    public decimal? PerDayUsd { get; set; }

    /// <summary>Tổng USD tối đa mỗi project trong một tháng UTC (project có thể siết hơn qua <c>quota.monthlyBudgetUsd</c>).</summary>
    public decimal? PerMonthUsd { get; set; }

    /// <summary>Số run tối đa mỗi project mỗi ngày UTC (dành cho gói thuê bao không tính theo token).</summary>
    public int? MaxRunsPerDay { get; set; }

    /// <summary>Số run tối đa cho một WorkRequest.</summary>
    public int? MaxRunsPerRequest { get; set; }
}

public sealed class CostOptions
{
    public const string SectionName = "Cost";

    /// <summary>Tắt thì không tính chi phí và không chặn ngân sách (metrics vẫn chạy).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>CLI không báo usage: ước tính token theo độ dài prompt/đầu ra thay vì để trống.</summary>
    public bool EstimateWhenUsageMissing { get; set; } = true;

    /// <summary>Số ký tự trung bình mỗi token khi ước tính theo độ dài.</summary>
    public int CharsPerToken { get; set; } = 4;

    /// <summary>Ước tính USD cho một run khi model chưa có giá (để ngân sách vẫn có số đặt chỗ thận trọng).</summary>
    public decimal FallbackEstimateUsd { get; set; } = 0.50m;

    /// <summary>
    /// Run xong mà không biết chi phí thực (model lạ): true = tính bằng đúng số đã đặt chỗ (thận trọng, không lách được ngân sách);
    /// false = tính 0. Gói thuê bao luôn tính 0 USD (chỉ đếm run).
    /// </summary>
    public bool CountEstimateWhenCostUnknown { get; set; } = true;

    /// <summary>Phần đặt chỗ mồ côi (Worker chết) tự hết hạn sau số phút này; phải lớn hơn timeout tier cao nhất.</summary>
    public int ReservationMinutes { get; set; } = 90;

    public BudgetLimitsOptions Budgets { get; set; } = new();

    /// <summary>Ước tính token theo tier dùng khi đặt chỗ ngân sách.</summary>
    public Dictionary<ModelTier, TierEstimate> TierEstimates { get; set; } =
        new()
        {
            [ModelTier.T0] = new() { InputTokens = 2_000, OutputTokens = 300 },
            [ModelTier.T1] = new() { InputTokens = 30_000, OutputTokens = 4_000 },
            [ModelTier.T2] = new() { InputTokens = 100_000, OutputTokens = 10_000 },
            [ModelTier.T3] = new() { InputTokens = 250_000, OutputTokens = 25_000 },
            [ModelTier.T4] = new() { InputTokens = 500_000, OutputTokens = 50_000 },
        };
}
