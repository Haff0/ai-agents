using System.Globalization;
using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Cost;

namespace Hrm.Application.Features.Cost;

/// <summary>
/// Dự báo chi cuối kỳ Day/Month từ rollup có marker độ phủ. Thiếu dữ liệu, giá hay ước tính lịch thì trả
/// insufficient và không đưa con số; không dùng cap lịch làm tiền tương lai.
/// </summary>
public static class CostForecaster
{
    public static CostForecastResult Forecast(CostForecastInput input, CostForecastOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        var skip = SkipReason(input);
        if (skip is not null)
            return CostForecastResult.Skipped(skip);
        try
        {
            return ForecastSupported(input, options);
        }
        catch (OverflowException)
        {
            return CostForecastResult.Unavailable(
                CostForecastStatus.InsufficientData,
                CostForecastReasons.AggregateOverflow
            );
        }
    }

    private static string? SkipReason(CostForecastInput input)
    {
        if (input.Scope is not (BudgetScope.Day or BudgetScope.Month))
            return CostForecastReasons.UnsupportedScope;
        if (input.LimitUsd is null)
            return CostForecastReasons.UnlimitedUsd;
        if (input.LimitUsd <= 0)
            return CostForecastReasons.NonPositiveCap;
        return IsOpenCanonicalPeriod(input) ? null : CostForecastReasons.ClosedOrInvalidPeriod;
    }

    private static bool IsOpenCanonicalPeriod(CostForecastInput input)
    {
        if (
            input.PeriodStartUtc is not { Kind: DateTimeKind.Utc } start
            || input.PeriodEndUtc is not { Kind: DateTimeKind.Utc } end
            || input.NowUtc.Kind != DateTimeKind.Utc
        )
            return false;
        var isOpen = start <= input.NowUtc && input.NowUtc < end;
        return isOpen && IsCanonical(input.Scope, input.ScopeKey, start, end);
    }

    private static bool IsCanonical(BudgetScope scope, string key, DateTime start, DateTime end) =>
        scope == BudgetScope.Day
            ? start.TimeOfDay == TimeSpan.Zero
                && end == start.AddDays(1)
                && key == start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : start.TimeOfDay == TimeSpan.Zero
                && start.Day == 1
                && end == start.AddMonths(1)
                && key == start.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static CostForecastResult ForecastSupported(
        CostForecastInput input,
        CostForecastOptions options
    )
    {
        var window = CostForecastWindow.For(input);
        var gate = CostForecastGate.Check(input, options, window);
        var summary = Summarize(window, gate);
        if (gate.Reasons.Count != 0)
            return summary with
            {
                Status = CostForecastStatus.InsufficientData,
                Reasons = gate.Reasons,
            };
        return Project(input, window, gate, summary);
    }

    // Số liệu quan sát luôn có thể giải thích dù không đủ dữ liệu để dự báo.
    private static CostForecastResult Summarize(
        CostForecastWindow window,
        CostForecastGateOutcome gate
    )
    {
        var baseline = CostForecastGate.Present(window.BaselineDays, gate.Days);
        var period = CostForecastGate.Present(window.PeriodDays, gate.Days);
        var all = CostForecastGate.Present(window.Required, gate.Days);
        var runs = all.Sum(day => (long)day.Runs);
        return new()
        {
            Status = CostForecastStatus.Sufficient,
            ObservedKnownUsd = period.Sum(day => day.CostUsd),
            BaselineRuns = baseline.Sum(day => day.Runs),
            BaselinePricedRuns = baseline.Sum(day => day.PricedRuns),
            PeriodRuns = period.Sum(day => day.Runs),
            PeriodPricedRuns = period.Sum(day => day.PricedRuns),
            UnpricedRatio =
                runs == 0 ? null : (decimal)(runs - all.Sum(day => (long)day.PricedRuns)) / runs,
            DataAsOfUtc = gate.Days.GetValueOrDefault(window.Today)?.ReadThroughUtc,
        };
    }

    private static CostForecastResult Project(
        CostForecastInput input,
        CostForecastWindow window,
        CostForecastGateOutcome gate,
        CostForecastResult summary
    )
    {
        var demand = window.BaselineDays.Select(day => gate.Days[day].CostUsd).ToArray();
        var baseline = CostForecastModel.BuildBaseline(demand, window.BaselineDays[0]);
        var frame = new CostForecastFrame(
            summary.ObservedKnownUsd,
            input.LimitUsd!.Value,
            summary.DataAsOfUtc!.Value,
            input.PeriodEndUtc!.Value
        );
        var scenario = CostForecastModel.Project(baseline, frame);
        return summary with
        {
            LowUsd = scenario.Low,
            ExpectedUsd = scenario.Expected,
            HighUsd = scenario.High,
            DailyBurnUsd = Math.Round(
                baseline.DailyExpected[(int)window.Today.DayOfWeek],
                6,
                MidpointRounding.ToEven
            ),
            ExpectedExhaustionUtc = scenario.ExhaustionUtc,
            ClippedDays = baseline.ClippedDays,
        };
    }
}
