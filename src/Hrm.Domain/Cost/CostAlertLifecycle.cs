using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Cost;

public static class CostAlertKinds
{
    public const string Threshold = "threshold";
    public const string Forecast = "forecast";
    public const string Anomaly = "anomaly";

    public static bool IsValid(string? value) => value is Threshold or Forecast or Anomaly;
}

public static class CostAlertStates
{
    public const string Open = "open";
    public const string Acknowledged = "acknowledged";
    public const string Snoozed = "snoozed";
    public const string Resolved = "resolved";

    public static bool IsValid(string? value) =>
        value is Open or Acknowledged or Snoozed or Resolved;
}

public static class CostAlertActions
{
    public const string Acknowledge = "acknowledge";
    public const string Snooze = "snooze";
    public const string Resolve = "resolve";

    public static bool IsValid(string? value) => value is Acknowledge or Snooze or Resolve;
}

/// <summary>Mã lỗi cố định của chuyển trạng thái; không chứa dữ liệu người dùng.</summary>
public sealed class CostAlertTransitionException(string code) : InvalidOperationException(code)
{
    public const string AlreadyResolved = "already_resolved";
    public const string ReasonRequired = "reason_required";
    public const string ReasonTooLong = "reason_too_long";
    public const string SnoozeRequired = "snooze_until_required";
    public const string SnoozeNotInFuture = "snooze_not_in_future";
    public const string SnoozeTooLong = "snooze_too_long";
    public const string InvalidAction = "invalid_action";

    public string Code { get; } = code;
}

/// <summary>Yêu cầu chuyển trạng thái; thời điểm snooze là UTC tuyệt đối do người gọi chọn.</summary>
public sealed record CostAlertTransition(
    string Action,
    string Actor,
    string? Reason = null,
    DateTime? SnoozeUntilUtc = null
);

/// <summary>
/// Vòng đời của một cảnh báo, tách khỏi snapshot bất biến của cảnh báo: không hàng = đang mở. Snooze hết hạn tự
/// trở lại "mở" khi đọc, không cần job. Resolved là trạng thái cuối.
/// </summary>
public sealed class CostAlertLifecycle : ITenantScoped
{
    public const int MaxReasonLength = 500;
    public const int MaxActorLength = 200;

    public Guid TenantId { get; private set; }
    public Guid AlertId { get; private set; }
    public Guid ProjectId { get; private set; }
    public string Kind { get; private set; } = "";
    public string State { get; private set; } = CostAlertStates.Open;
    public DateTime? SnoozedUntilUtc { get; private set; }
    public string? Reason { get; private set; }
    public string ChangedBy { get; private set; } = "";
    public DateTime ChangedUtc { get; private set; }

    private CostAlertLifecycle() { }

    public static CostAlertLifecycle Open(Guid tenantId, Guid alertId, Guid projectId, string kind)
    {
        if (tenantId == Guid.Empty || alertId == Guid.Empty || projectId == Guid.Empty)
            throw new ArgumentException("Lifecycle requires tenant, alert and project identities.");
        if (!CostAlertKinds.IsValid(kind))
            throw new ArgumentException("Invalid alert kind.", nameof(kind));
        return new()
        {
            TenantId = tenantId,
            AlertId = alertId,
            ProjectId = projectId,
            Kind = kind,
        };
    }

    /// <summary>Trạng thái hiệu lực tại <paramref name="nowUtc"/>: snooze hết hạn đọc ra là "open".</summary>
    public string EffectiveState(DateTime nowUtc) =>
        State == CostAlertStates.Snoozed && SnoozedUntilUtc <= nowUtc
            ? CostAlertStates.Open
            : State;

    public void Apply(CostAlertTransition transition, DateTime nowUtc, TimeSpan maxSnooze)
    {
        if (nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Lifecycle clock must be UTC.", nameof(nowUtc));
        if (State == CostAlertStates.Resolved)
            throw new CostAlertTransitionException(CostAlertTransitionException.AlreadyResolved);
        var reason = NormalizeReason(transition.Reason);
        switch (transition.Action)
        {
            case CostAlertActions.Acknowledge:
                Set(CostAlertStates.Acknowledged, null, reason, transition.Actor, nowUtc);
                break;
            case CostAlertActions.Snooze:
                Snooze(transition, reason, nowUtc, maxSnooze);
                break;
            case CostAlertActions.Resolve:
                Set(CostAlertStates.Resolved, null, reason, transition.Actor, nowUtc);
                break;
            default:
                throw new CostAlertTransitionException(CostAlertTransitionException.InvalidAction);
        }
    }

    private void Snooze(
        CostAlertTransition transition,
        string? reason,
        DateTime nowUtc,
        TimeSpan maxSnooze
    )
    {
        if (reason is null)
            throw new CostAlertTransitionException(CostAlertTransitionException.ReasonRequired);
        if (transition.SnoozeUntilUtc is not { Kind: DateTimeKind.Utc } until)
            throw new CostAlertTransitionException(CostAlertTransitionException.SnoozeRequired);
        if (until <= nowUtc)
            throw new CostAlertTransitionException(CostAlertTransitionException.SnoozeNotInFuture);
        if (until - nowUtc > maxSnooze)
            throw new CostAlertTransitionException(CostAlertTransitionException.SnoozeTooLong);
        Set(CostAlertStates.Snoozed, until, reason, transition.Actor, nowUtc);
    }

    private void Set(string state, DateTime? until, string? reason, string actor, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > MaxActorLength)
            throw new ArgumentException("Lifecycle actor is required and bounded.");
        State = state;
        SnoozedUntilUtc = until;
        Reason = reason;
        ChangedBy = actor;
        ChangedUtc = nowUtc;
    }

    private static string? NormalizeReason(string? reason)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        return trimmed.Length > MaxReasonLength
            ? throw new CostAlertTransitionException(CostAlertTransitionException.ReasonTooLong)
            : trimmed;
    }
}
