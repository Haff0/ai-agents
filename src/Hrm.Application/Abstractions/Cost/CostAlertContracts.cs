using Hrm.Domain.Cost;

namespace Hrm.Application.Abstractions.Cost;

public sealed class CostAlertOptions
{
    public const string SectionName = "Cost:Alerts";

    public int MaxSnoozeDays { get; set; } = 14;
    public int DefaultPageSize { get; set; } = 50;
    public int MaxPageSize { get; set; } = 100;
    public int MaxForecastBudgets { get; set; } = 8;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        Check(errors, nameof(MaxSnoozeDays), MaxSnoozeDays, 1, 90);
        Check(errors, nameof(MaxPageSize), MaxPageSize, 1, 200);
        Check(errors, nameof(DefaultPageSize), DefaultPageSize, 1, MaxPageSize);
        Check(errors, nameof(MaxForecastBudgets), MaxForecastBudgets, 1, 32);
        return errors;
    }

    private static void Check(List<string> errors, string name, int value, int min, int max)
    {
        if (value < min || value > max)
            errors.Add($"{SectionName}:{name} must be in {min}..{max}.");
    }
}

/// <summary>Một cảnh báo (ngưỡng, dự báo hoặc bất thường) cùng trạng thái vòng đời hiệu lực.</summary>
public sealed record CostAlertView
{
    public Guid Id { get; init; }
    public string Kind { get; init; } = "";
    public Guid ProjectId { get; init; }
    public string Severity { get; init; } = "";
    public string State { get; init; } = CostAlertStates.Open;
    public string Subject { get; init; } = "";
    public decimal Observed { get; init; }
    public decimal Reference { get; init; }
    public DateTime? PeriodStartUtc { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? SnoozedUntilUtc { get; init; }
    public string? StateReason { get; init; }
    public string? StateChangedBy { get; init; }
    public DateTime? StateChangedUtc { get; init; }
    public string ExplainJson { get; init; } = "{}";
}

public sealed record CostAlertFilter(
    string? Kind = null,
    string? State = null,
    string? Severity = null,
    string? Cursor = null,
    int? Take = null
);

public sealed record CostAlertPage(IReadOnlyList<CostAlertView> Items, string? NextCursor);

public static class CostPolicySources
{
    public const string Project = "project";
    public const string Tenant = "tenant";
    public const string Default = "default";
}

public sealed record CostPolicyView(
    string Source,
    bool Enabled,
    IReadOnlyList<int> Thresholds,
    DateTime? UpdatedUtc
);

public sealed record CostPolicyUpdate(bool Enabled, IReadOnlyList<int> Thresholds);

/// <summary>Dự báo của một Budget Day/Month đang mở; số liệu null khi chưa đủ dữ liệu, kèm lý do cố định.</summary>
public sealed record CostForecastView
{
    public Guid BudgetId { get; init; }
    public string Scope { get; init; } = "";
    public string ScopeKey { get; init; } = "";
    public string Status { get; init; } = "";
    public bool InsufficientData { get; init; }
    public IReadOnlyList<string> Reasons { get; init; } = [];
    public decimal? LimitUsd { get; init; }
    public decimal ObservedKnownUsd { get; init; }
    public decimal? LowUsd { get; init; }
    public decimal? ExpectedUsd { get; init; }
    public decimal? HighUsd { get; init; }
    public decimal? DailyBurnUsd { get; init; }
    public DateTime? ExpectedExhaustionUtc { get; init; }
    public DateTime? DataAsOfUtc { get; init; }
    public decimal? UnpricedRatio { get; init; }
    public string Algorithm { get; init; } = "";
    public string Lineage { get; init; } = "";
}

public static class CostAlertErrors
{
    public const string AlertNotFound = "alert_not_found";
    public const string InvalidFilter = "invalid_filter";
    public const string InvalidCursor = "invalid_cursor";
    public const string InvalidPolicy = "invalid_policy";
    public const string Conflict = "conflict";
}

public sealed class CostAlertRequestException(string code) : InvalidOperationException(code)
{
    public string Code { get; } = code;
}

/// <summary>
/// Đọc/xử lý cảnh báo chi phí và chính sách của một project. Không tự kiểm quyền: bên gọi (controller) phải kiểm
/// quyền project (Read để xem, Configure để đổi) trước khi gọi.
/// </summary>
public interface ICostAlertService
{
    Task<CostAlertPage> ListAsync(Guid projectId, CostAlertFilter filter, CancellationToken ct);

    /// <summary>null khi cảnh báo không thuộc project; ném <see cref="CostAlertTransitionException"/> khi chuyển không hợp lệ.</summary>
    Task<CostAlertView?> TransitionAsync(
        Guid projectId,
        Guid alertId,
        CostAlertTransition transition,
        CancellationToken ct
    );

    Task<CostPolicyView> GetPolicyAsync(Guid projectId, CancellationToken ct);

    Task<CostPolicyView> SetPolicyAsync(
        Guid projectId,
        CostPolicyUpdate update,
        string actor,
        CancellationToken ct
    );

    Task<IReadOnlyList<CostForecastView>> ForecastAsync(Guid projectId, CancellationToken ct);
}
