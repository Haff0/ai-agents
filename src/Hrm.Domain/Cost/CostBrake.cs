using Hrm.Domain.Common;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Cost;

/// <summary>Nguồn kích hoạt MỚI có thể bị phanh; run đang chạy và yêu cầu API tường minh không bao giờ bị phanh.</summary>
public static class CostBrakeSources
{
    public static readonly IReadOnlyList<string> All =
    [
        RunTriggerSources.Schedule,
        RunTriggerSources.Chat,
        RunTriggerSources.IssueIntake,
    ];

    public static bool IsBrakeable(string? value) => value is not null && All.Contains(value);
}

public static class CostBrakeModes
{
    public const string DryRun = "dry_run";
    public const string Enforce = "enforce";

    public static bool IsValid(string? value) => value is DryRun or Enforce;
}

public static class CostBrakeStates
{
    public const string Tripped = "tripped";
    public const string Released = "released";
}

/// <summary>Mã lỗi cố định của thao tác phanh; không chứa dữ liệu người dùng.</summary>
public sealed class CostBrakeException(string code) : InvalidOperationException(code)
{
    public const string AlreadyReleased = "already_released";
    public const string ReasonRequired = "reason_required";
    public const string ReasonTooLong = "reason_too_long";

    public string Code { get; } = code;
}

/// <summary>
/// Phanh theo project × nguồn: khi đang tripped và mode enforce, nguồn đó không nhận việc mới. Phanh chỉ tạm dừng
/// việc mới, không huỷ run, không đổi hay bỏ qua trần của Budget. Lưu bền nên sống sót khi Worker khởi động lại.
/// </summary>
public sealed class CostBrake : Entity<Guid>, ITenantScoped
{
    public const int MaxReasonLength = 500;
    public const int MaxActorLength = 200;
    public const int MaxTriggerLength = 64;

    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public string Source { get; private set; } = "";
    public string Mode { get; private set; } = CostBrakeModes.DryRun;
    public string State { get; private set; } = CostBrakeStates.Tripped;
    public string Trigger { get; private set; } = "";
    public Guid? TriggerAlertId { get; private set; }
    public DateTime TrippedUtc { get; private set; }
    public DateTime? ReleasedUtc { get; private set; }
    public string? ReleasedBy { get; private set; }
    public string? ReleaseReason { get; private set; }

    private CostBrake() { }

    public static CostBrake Trip(CostBrakeTrip trip, DateTime nowUtc)
    {
        var valid =
            trip.TenantId != Guid.Empty
            && trip.ProjectId != Guid.Empty
            && CostBrakeSources.IsBrakeable(trip.Source)
            && CostBrakeModes.IsValid(trip.Mode)
            && !string.IsNullOrWhiteSpace(trip.Trigger)
            && trip.Trigger.Length <= MaxTriggerLength
            && nowUtc.Kind == DateTimeKind.Utc;
        if (!valid)
            throw new ArgumentException("Invalid cost brake.");
        return new()
        {
            Id = Guid.NewGuid(),
            TenantId = trip.TenantId,
            ProjectId = trip.ProjectId,
            Source = trip.Source,
            Mode = trip.Mode,
            Trigger = trip.Trigger,
            TriggerAlertId = trip.TriggerAlertId,
            TrippedUtc = nowUtc,
        };
    }

    /// <summary>Mở lại cần người có quyền, kèm lý do bắt buộc; không có đường tự mở.</summary>
    public void Release(string actor, string? reason, DateTime nowUtc)
    {
        if (State == CostBrakeStates.Released)
            throw new CostBrakeException(CostBrakeException.AlreadyReleased);
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new CostBrakeException(CostBrakeException.ReasonRequired);
        if (trimmed.Length > MaxReasonLength)
            throw new CostBrakeException(CostBrakeException.ReasonTooLong);
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > MaxActorLength)
            throw new ArgumentException("Release actor is required and bounded.");
        if (nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Release clock must be UTC.");
        State = CostBrakeStates.Released;
        ReleasedUtc = nowUtc;
        ReleasedBy = actor;
        ReleaseReason = trimmed;
    }
}

public sealed record CostBrakeTrip(
    Guid TenantId,
    Guid ProjectId,
    string Source,
    string Mode,
    string Trigger,
    Guid? TriggerAlertId
);
