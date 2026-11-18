using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hrm.Contracts.Events;

/// <summary>
/// Sự kiện vòng đời gửi ra ngoài qua webhook (plan 020). Đây là hợp đồng công khai với bên nhận: chỉ chứa định danh,
/// trạng thái và liên kết, KHÔNG chứa mã nguồn, diff, log hay nội dung kết quả của AI.
/// Thay đổi tương thích (thêm trường) giữ nguyên <see cref="SchemaVersion"/>; thay đổi phá vỡ phải tăng phiên bản.
/// </summary>
/// <param name="SchemaVersion">Phiên bản schema của payload (hiện là <see cref="NotificationEvent.CurrentSchemaVersion"/>).</param>
/// <param name="EventId">Ổn định giữa các lần gửi lại: bên nhận dùng để khử trùng lặp (giao theo at-least-once).</param>
/// <param name="Type">Tên loại sự kiện, gồm BudgetThresholdCrossed opt-in với payload cost riêng.</param>
public sealed record NotificationEvent(
    int SchemaVersion,
    Guid EventId,
    string Type,
    DateTime OccurredUtc,
    string CorrelationId,
    Guid TenantId,
    Guid ProjectId,
    NotificationWorkRequestRef? WorkRequest,
    NotificationCostAlertRef? CostAlert = null
)
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static NotificationEvent? FromJson(string json) =>
        JsonSerializer.Deserialize<NotificationEvent>(json, Json);

    /// <summary>New type không giả WorkRequest, legacy type giữ hình dạng cũ.</summary>
    public bool HasValidShape()
    {
        if (Type != "BudgetThresholdCrossed")
            return WorkRequest is not null && CostAlert is null;
        return HasValidCostIdentity() && HasValidCostAmounts() && HasValidCostPeriod();
    }

    private bool HasValidCostIdentity()
    {
        var cost = CostAlert;
        return WorkRequest is null
            && cost is not null
            && cost.Id != Guid.Empty
            && EventId == cost.Id
            && cost.BudgetId != Guid.Empty
            && TenantId != Guid.Empty
            && ProjectId != Guid.Empty
            && SchemaVersion == CurrentSchemaVersion
            && OccurredUtc.Kind == DateTimeKind.Utc
            && CorrelationId is not null
            && CorrelationId.Length <= 200
            && !CorrelationId.Any(char.IsControl)
            && cost.ThresholdPercent is >= 1 and <= 100
            && cost.LimitUsd > 0
            && cost.Scope is ("Day" or "Month" or "Plan" or "ScheduleMonth")
            && ValidCostLink(cost.Link);
    }

    private bool HasValidCostAmounts() =>
        new[] { CostAlert!.LimitUsd, CostAlert.SpentUsd, CostAlert.ActiveReservedUsd }.All(amount =>
            amount >= 0 && amount < 1_000_000_000_000m && decimal.Round(amount, 6) == amount
        );

    private bool HasValidCostPeriod()
    {
        var cost = CostAlert!;
        if (cost.Scope == "Plan")
            return cost.PeriodStartUtc is null && cost.PeriodEndUtc is null;
        if (
            cost.PeriodStartUtc?.Kind != DateTimeKind.Utc
            || cost.PeriodEndUtc?.Kind != DateTimeKind.Utc
        )
            return false;
        var start = cost.PeriodStartUtc.Value;
        var end = cost.PeriodEndUtc.Value;
        if (
            start.TimeOfDay != TimeSpan.Zero
            || start >= end
            || OccurredUtc < start
            || OccurredUtc >= end
        )
            return false;
        if (cost.Scope == "Day")
            return start.Date != DateTime.MaxValue.Date && end == start.AddDays(1);
        return start.Day == 1
            && !(start.Year == 9999 && start.Month == 12)
            && end == start.AddMonths(1);
    }

    public const string CostReportPath = "/api/reports/cost?groupBy=project";

    public static string BuildCostReportLink(string? publicBaseUrl) =>
        string.IsNullOrWhiteSpace(publicBaseUrl)
            ? CostReportPath
            : publicBaseUrl.Trim().TrimEnd('/') + CostReportPath;

    private static bool ValidCostLink(string? link)
    {
        if (string.IsNullOrWhiteSpace(link) || link.Length > 2048 || link.Any(char.IsControl))
            return false;
        if (link == CostReportPath)
            return true;
        return Uri.TryCreate(link, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Fragment)
            && uri.AbsolutePath.EndsWith("/api/reports/cost", StringComparison.Ordinal)
            && uri.Query == "?groupBy=project";
    }
}

/// <param name="Id">Id của WorkRequest.</param>
/// <param name="Title">Tiêu đề (đã cắt ngắn).</param>
/// <param name="Status">Trạng thái tại thời điểm phát sự kiện (Completed | Failed | Cancelled | ...).</param>
/// <param name="Link">Liên kết tới request: tuyệt đối khi cấu hình <c>Notifications:PublicBaseUrl</c>, nếu không là đường dẫn tương đối.</param>
public sealed record NotificationWorkRequestRef(Guid Id, string Title, string Status, string Link);

/// <summary>Tham chiếu cost chỉ gồm ID/số tiền đã quan sát, không prompt/code/ScopeKey tuỳ ý.</summary>
public sealed record NotificationCostAlertRef
{
    public Guid Id { get; init; }
    public Guid BudgetId { get; init; }
    public string Scope { get; init; } = "";
    public int ThresholdPercent { get; init; }
    public decimal LimitUsd { get; init; }
    public decimal SpentUsd { get; init; }
    public decimal ActiveReservedUsd { get; init; }
    public DateTime? PeriodStartUtc { get; init; }
    public DateTime? PeriodEndUtc { get; init; }
    public string Link { get; init; } = "";
}
