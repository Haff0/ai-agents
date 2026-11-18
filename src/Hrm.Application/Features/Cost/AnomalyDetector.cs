using Hrm.Application.Abstractions.Cost;

namespace Hrm.Application.Features.Cost;

/// <summary>
/// Luật xác định `mad-ratio-hourly-v1` trên rollup giờ và AgentRun gần đây. Thuần: cùng dữ liệu cho cùng kết quả,
/// không đọc nội dung prompt hay mã. Luật rollup bị bỏ (kèm lý do cố định) khi thiếu độ phủ hoặc project đang ấm.
/// </summary>
public static class AnomalyDetector
{
    public static CostAnomalyResult Detect(AnomalyInput input, CostAnomalyOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        if (input.NowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Anomaly clock must be UTC.", nameof(input));
        try
        {
            return DetectChecked(new AnomalyContext(input, options));
        }
        catch (OverflowException)
        {
            return new() { SkippedReasons = [CostAnomalyReasons.AggregateOverflow] };
        }
    }

    private static CostAnomalyResult DetectChecked(AnomalyContext context)
    {
        var findings = AnomalyRunRules.Detect(context).ToList();
        var reasons = AnomalyCoverageGate.Check(context);
        if (reasons.Count == 0)
            findings.AddRange(AnomalyHourlyRules.Detect(context));
        return new()
        {
            Findings = findings
                .OrderBy(finding => finding.Rule, StringComparer.Ordinal)
                .ThenBy(finding => finding.SubjectKey, StringComparer.Ordinal)
                .ThenBy(finding => finding.WindowStartUtc)
                .ToList(),
            SkippedReasons = reasons,
        };
    }
}

/// <summary>Điều kiện để tin rollup giờ: marker đủ và mới, giờ vừa đóng đã được đọc hết, project đã qua giai đoạn ấm.</summary>
internal static class AnomalyCoverageGate
{
    public static IReadOnlyList<string> Check(AnomalyContext c)
    {
        var reasons = new CostForecastReasonSet();
        if (c.Input.SourceLimitExceeded)
            reasons.Add(CostAnomalyReasons.SourceLimit);
        var byDay = CostForecastGate.IndexDays(c.Input.Days, reasons);
        if (!HasValidHourlyRows(c))
            reasons.Add(CostAnomalyReasons.InvalidSource);
        AddCoverage(c, byDay, reasons);
        AddWarmup(c, byDay, reasons);
        return reasons.Items;
    }

    private static bool HasValidHourlyRows(AnomalyContext c) =>
        c.Input.Hourly.All(row =>
            row.HourUtc.Kind == DateTimeKind.Utc
            && row.HourUtc.Ticks % TimeSpan.TicksPerHour == 0
            && row.Runs >= 0
            && row.PricedRuns >= 0
            && row.PricedRuns <= row.Runs
            && row.CostUsd >= 0
        );

    private static void AddCoverage(
        AnomalyContext c,
        Dictionary<DateTime, CostForecastDay> byDay,
        CostForecastReasonSet reasons
    )
    {
        var clock = new CoverageClock(
            c.Input.NowUtc,
            c.Options.MaxCoverageAgeHours,
            c.Options.MaxCurrentCoverageAgeSeconds
        );
        var hourDay = c.HourStartUtc.Date;
        for (var back = 0; back <= CostAnomalyOptions.BaselineDays; back++)
        {
            var day = hourDay.AddDays(-back);
            reasons.Add(CostForecastGate.CoverageReason(byDay.GetValueOrDefault(day), day, clock));
        }
        // Giờ vừa đóng phải nằm trong phần ngày đã được đọc.
        if (byDay.GetValueOrDefault(hourDay)?.ReadThroughUtc < c.HourEndUtc)
            reasons.Add(CostForecastReasons.CoverageIncomplete);
    }

    private static void AddWarmup(
        AnomalyContext c,
        Dictionary<DateTime, CostForecastDay> byDay,
        CostForecastReasonSet reasons
    )
    {
        var hourDay = c.HourStartUtc.Date;
        var active = Enumerable
            .Range(1, CostAnomalyOptions.BaselineDays)
            .Count(back => byDay.GetValueOrDefault(hourDay.AddDays(-back))?.Runs > 0);
        if (active < c.Options.WarmupActiveDays)
            reasons.Add(CostAnomalyReasons.WarmingUp);
    }
}
