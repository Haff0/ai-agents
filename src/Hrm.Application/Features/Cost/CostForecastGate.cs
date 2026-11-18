using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Cost;

namespace Hrm.Application.Features.Cost;

/// <summary>Các ngày UTC cần có marker: 28 ngày nền đóng và các ngày của kỳ tính đến hôm nay.</summary>
internal sealed record CostForecastWindow(
    DateTime Today,
    IReadOnlyList<DateTime> BaselineDays,
    IReadOnlyList<DateTime> PeriodDays
)
{
    public IEnumerable<DateTime> Required => BaselineDays.Union(PeriodDays);

    public static CostForecastWindow For(CostForecastInput input)
    {
        var today = input.NowUtc.Date;
        var baseline = Enumerable
            .Range(1, CostForecastOptions.BaselineDays)
            .Reverse()
            .Select(back => today.AddDays(-back))
            .ToArray();
        var first = input.PeriodStartUtc!.Value.Date;
        var length = (int)(today - first).TotalDays + 1;
        var period = Enumerable.Range(0, length).Select(offset => first.AddDays(offset)).ToArray();
        return new(today, baseline, period);
    }
}

internal sealed record CostForecastGateOutcome(
    IReadOnlyList<string> Reasons,
    IReadOnlyDictionary<DateTime, CostForecastDay> Days
);

/// <summary>Thứ tự lý do cố định: validation, coverage, rồi mẫu/định giá/nguồn; trùng lặp bị bỏ.</summary>
internal sealed class CostForecastReasonSet
{
    private readonly List<string> _items = [];

    public IReadOnlyList<string> Items => _items;

    public void Add(string? reason)
    {
        if (
            reason is not null
            && !_items.Contains(reason)
            && _items.Count < CostForecastReasons.MaxReasons
        )
            _items.Add(reason);
    }
}

internal readonly record struct CoverageClock(
    DateTime NowUtc,
    int MaxClosedAgeHours,
    int MaxCurrentAgeSeconds
);

internal static class CostForecastGate
{
    public static CostForecastGateOutcome Check(
        CostForecastInput input,
        CostForecastOptions options,
        CostForecastWindow window
    )
    {
        var reasons = new CostForecastReasonSet();
        if (input.SourceLimitExceeded)
            reasons.Add(CostForecastReasons.SourceLimit);
        var byDay = IndexDays(input.Days, reasons);
        foreach (var day in window.Required)
            reasons.Add(CoverageReason(byDay.GetValueOrDefault(day), day, input, options));
        AddSampleReasons(input, options, window, byDay, reasons);
        return new(reasons.Items, byDay);
    }

    internal static Dictionary<DateTime, CostForecastDay> IndexDays(
        IReadOnlyList<CostForecastDay> days,
        CostForecastReasonSet reasons
    )
    {
        var index = new Dictionary<DateTime, CostForecastDay>();
        foreach (var day in days)
        {
            if (IsValidSource(day) && index.TryAdd(day.DayUtc, day))
                continue;
            reasons.Add(CostForecastReasons.InvalidSource);
        }
        return index;
    }

    private static bool IsValidSource(CostForecastDay day)
    {
        var hasValidCounts =
            day.Runs >= 0
            && day.PricedRuns >= 0
            && day.PricedRuns <= day.Runs
            && day.ScheduleRuns >= 0
            && day.ScheduleRuns <= day.Runs
            && day.UnknownRuns >= 0
            && day.UnknownRuns <= day.Runs;
        var hasValidMoney =
            day.CostUsd >= 0
            && day.CostUsd < CostRollup.MaximumCostExclusive
            && decimal.Round(day.CostUsd, CostRollup.MoneyScale) == day.CostUsd
            && (day.PricedRuns > 0 || day.CostUsd == 0);
        var hasValidDay =
            day.DayUtc.Kind == DateTimeKind.Utc && day.DayUtc.TimeOfDay == TimeSpan.Zero;
        return hasValidCounts && hasValidMoney && hasValidDay;
    }

    private static string? CoverageReason(
        CostForecastDay? day,
        DateTime dayUtc,
        CostForecastInput input,
        CostForecastOptions options
    ) =>
        CoverageReason(
            day,
            dayUtc,
            new(input.NowUtc, options.MaxCoverageAgeHours, options.MaxCurrentCoverageAgeSeconds)
        );

    /// <summary>Dùng chung với phát hiện bất thường: cùng định nghĩa "marker đủ và còn mới".</summary>
    internal static string? CoverageReason(
        CostForecastDay? day,
        DateTime dayUtc,
        CoverageClock clock
    )
    {
        if (day is null || day.Coverage == CostForecastCoverageState.Missing)
            return CostForecastReasons.CoverageMissing;
        if (day.Coverage == CostForecastCoverageState.Invalid)
            return CostForecastReasons.InvalidCoverage;
        return dayUtc == clock.NowUtc.Date
            ? CurrentDayReason(day, clock)
            : ClosedDayReason(day, clock);
    }

    // Ngày đang mở chỉ phủ đến ReadThrough; đúng 00:00 (ReadThrough == Day) là khoảng rỗng hợp lệ.
    private static string? CurrentDayReason(CostForecastDay day, CoverageClock clock)
    {
        if (
            day.Coverage != CostForecastCoverageState.Partial
            || day.ReadThroughUtc is not { } readThrough
            || readThrough < day.DayUtc
            || readThrough > clock.NowUtc
        )
            return CostForecastReasons.InvalidCoverage;
        return (clock.NowUtc - readThrough).TotalSeconds > clock.MaxCurrentAgeSeconds
            ? CostForecastReasons.CoverageStale
            : null;
    }

    private static string? ClosedDayReason(CostForecastDay day, CoverageClock clock)
    {
        if (day.Coverage == CostForecastCoverageState.Partial)
            return CostForecastReasons.CoverageIncomplete;
        if (day.CompletedUtc is not { } completed || completed > clock.NowUtc)
            return CostForecastReasons.InvalidCoverage;
        return (clock.NowUtc - completed).TotalHours > clock.MaxClosedAgeHours
            ? CostForecastReasons.CoverageStale
            : null;
    }

    private static void AddSampleReasons(
        CostForecastInput input,
        CostForecastOptions options,
        CostForecastWindow window,
        IReadOnlyDictionary<DateTime, CostForecastDay> byDay,
        CostForecastReasonSet reasons
    )
    {
        var baseline = Present(window.BaselineDays, byDay);
        if (
            baseline.Count(day => day.Coverage == CostForecastCoverageState.Complete)
            < window.BaselineDays.Count
        )
            reasons.Add(CostForecastReasons.InsufficientDays);
        if (baseline.Sum(day => (long)day.PricedRuns) < options.MinPricedRuns)
            reasons.Add(CostForecastReasons.InsufficientRuns);
        var observed = Present(window.Required, byDay);
        if (observed.Any(day => day.Runs > day.PricedRuns))
            reasons.Add(CostForecastReasons.UnpricedRuns);
        if (observed.Any(day => day.UnknownRuns > 0))
            reasons.Add(CostForecastReasons.TriggerCoverageIncomplete);
        if (input.HasActiveSchedule || observed.Any(day => day.ScheduleRuns > 0))
            reasons.Add(CostForecastReasons.ScheduledEstimateUnavailable);
    }

    public static List<CostForecastDay> Present(
        IEnumerable<DateTime> days,
        IReadOnlyDictionary<DateTime, CostForecastDay> byDay
    ) => days.Select(day => byDay.GetValueOrDefault(day)).OfType<CostForecastDay>().ToList();
}
