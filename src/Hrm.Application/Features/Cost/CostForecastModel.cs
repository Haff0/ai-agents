namespace Hrm.Application.Features.Cost;

/// <summary>Nền sau winsor theo thứ trong tuần: tốc độ chi kỳ vọng mỗi thứ và độ lệch dư empirical.</summary>
internal sealed record CostForecastBaseline(
    IReadOnlyList<decimal> DailyExpected,
    decimal ResidualLow,
    decimal ResidualHigh,
    decimal WeightedMean,
    int ClippedDays
);

/// <summary>Phần còn lại của kỳ cần dự báo: từ mốc dữ liệu đã đọc tới hết kỳ.</summary>
internal sealed record CostForecastFrame(
    decimal ObservedUsd,
    decimal LimitUsd,
    DateTime DataAsOfUtc,
    DateTime PeriodEndUtc
);

internal sealed record CostForecastScenario(
    decimal Low,
    decimal Expected,
    decimal High,
    DateTime? ExhaustionUtc
);

internal readonly record struct ForecastSegment(DateTime StartUtc, DateTime EndUtc)
{
    public DayOfWeek Weekday => StartUtc.DayOfWeek;
    public decimal Fraction => (decimal)(EndUtc - StartUtc).Ticks / TimeSpan.TicksPerDay;
}

/// <summary>
/// wma-weekday-winsor-v1: winsor riêng từng thứ, trung bình có trọng số recency và kịch bản dư empirical.
/// Thuần decimal xác định; không giờ hệ thống, random hay IO. Không phải khoảng tin cậy đã hiệu chuẩn.
/// </summary>
internal static class CostForecastModel
{
    private const decimal Scale = 1_000_000m;
    private const int WinsorMadFactor = 3;

    public static CostForecastBaseline BuildBaseline(
        IReadOnlyList<decimal> demand,
        DateTime firstDayUtc
    )
    {
        var (clipped, clippedDays) = Winsorize(demand, firstDayUtc);
        var expected = WeightedWeekdayMeans(clipped, firstDayUtc);
        var residuals = clipped
            .Select((value, i) => value - expected[(int)firstDayUtc.AddDays(i).DayOfWeek])
            .Order()
            .ToArray();
        return new(
            expected,
            residuals[QuantileIndex(residuals.Length, 10)],
            residuals[QuantileIndex(residuals.Length, 90)],
            WeightedMean(clipped),
            clippedDays
        );
    }

    // Winsor toàn chuỗi bằng một median sẽ xóa pattern tuần hợp lệ, nên mỗi thứ có median/MAD riêng.
    private static (decimal[] Values, int ClippedDays) Winsorize(
        IReadOnlyList<decimal> demand,
        DateTime firstDayUtc
    )
    {
        var caps = new decimal[7];
        foreach (var weekday in Enum.GetValues<DayOfWeek>())
            caps[(int)weekday] = UpperCap(WeekdaySamples(demand, firstDayUtc, weekday));
        var values = demand
            .Select((value, i) => Math.Min(value, caps[(int)firstDayUtc.AddDays(i).DayOfWeek]))
            .ToArray();
        var clippedDays = demand.Where((value, i) => value > values[i]).Count();
        return (values, clippedDays);
    }

    private static decimal[] WeekdaySamples(
        IReadOnlyList<decimal> demand,
        DateTime firstDayUtc,
        DayOfWeek weekday
    ) => demand.Where((_, i) => firstDayUtc.AddDays(i).DayOfWeek == weekday).ToArray();

    private static decimal UpperCap(decimal[] samples)
    {
        var median = Median(samples);
        var mad = Median(samples.Select(value => Math.Abs(value - median)).ToArray());
        return mad == 0 ? median : median + WinsorMadFactor * mad;
    }

    private static decimal Median(decimal[] values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    // Trọng số nguyên i+1 từ ngày cũ tới mới; m=0 cho mọi tốc độ 0, không chia 0.
    private static decimal[] WeightedWeekdayMeans(decimal[] values, DateTime firstDayUtc)
    {
        var sums = new decimal[7];
        var weights = new decimal[7];
        for (var i = 0; i < values.Length; i++)
        {
            var weekday = (int)firstDayUtc.AddDays(i).DayOfWeek;
            sums[weekday] += (i + 1) * values[i];
            weights[weekday] += i + 1;
        }
        return sums.Select((sum, weekday) => weights[weekday] == 0 ? 0m : sum / weights[weekday])
            .ToArray();
    }

    private static decimal WeightedMean(decimal[] values)
    {
        var weighted = values.Select((value, i) => (i + 1) * value).Sum();
        return weighted / values.Select((_, i) => (decimal)(i + 1)).Sum();
    }

    // Nearest-rank: index = ceil(p*N/100) - 1 bằng số nguyên.
    private static int QuantileIndex(int count, int percent) => (percent * count + 99) / 100 - 1;

    public static CostForecastScenario Project(
        CostForecastBaseline baseline,
        CostForecastFrame frame
    )
    {
        var segments = Segments(frame.DataAsOfUtc, frame.PeriodEndUtc);
        decimal low = frame.ObservedUsd,
            expected = frame.ObservedUsd,
            high = frame.ObservedUsd;
        foreach (var segment in segments)
        {
            var daily = baseline.DailyExpected[(int)segment.Weekday];
            low += LowDaily(baseline, daily) * segment.Fraction;
            expected += daily * segment.Fraction;
            high += HighDaily(baseline, daily) * segment.Fraction;
        }
        return Quantize(low, expected, high, FindExhaustion(baseline, frame, segments));
    }

    private static decimal LowDaily(CostForecastBaseline baseline, decimal expected) =>
        Math.Max(0m, Math.Min(expected, expected + baseline.ResidualLow));

    private static decimal HighDaily(CostForecastBaseline baseline, decimal expected) =>
        Math.Max(expected, expected + baseline.ResidualHigh);

    private static List<ForecastSegment> Segments(DateTime fromUtc, DateTime toUtc)
    {
        var segments = new List<ForecastSegment>();
        for (var cursor = fromUtc; cursor < toUtc; )
        {
            var next = cursor.Date.AddDays(1) < toUtc ? cursor.Date.AddDays(1) : toUtc;
            segments.Add(new(cursor, next));
            cursor = next;
        }
        return segments;
    }

    // Low floor, expected ToEven, high ceil ở 6 chữ số rồi kẹp thứ tự: alert so đúng giá trị đã lượng tử hóa.
    private static CostForecastScenario Quantize(
        decimal low,
        decimal expected,
        decimal high,
        DateTime? exhaustionUtc
    )
    {
        var lowQ = Math.Floor(low * Scale) / Scale;
        var highQ = Math.Ceiling(high * Scale) / Scale;
        var expectedQ = Math.Clamp(
            Math.Round(expected, 6, MidpointRounding.ToEven),
            lowQ,
            Math.Max(lowQ, highQ)
        );
        return new(lowQ, expectedQ, Math.Max(highQ, expectedQ), exhaustionUtc);
    }

    // Đoạn đầu tiên mà tích lũy expected chạm trần; nội suy tuyến tính trong đoạn, làm tròn tick lên.
    private static DateTime? FindExhaustion(
        CostForecastBaseline baseline,
        CostForecastFrame frame,
        IReadOnlyList<ForecastSegment> segments
    )
    {
        if (frame.ObservedUsd >= frame.LimitUsd)
            return frame.DataAsOfUtc;
        var cumulative = frame.ObservedUsd;
        foreach (var segment in segments)
        {
            var amount = baseline.DailyExpected[(int)segment.Weekday] * segment.Fraction;
            if (amount > 0 && cumulative + amount >= frame.LimitUsd)
                return ExhaustionInside(segment, (frame.LimitUsd - cumulative) / amount, frame);
            cumulative += amount;
        }
        return null;
    }

    private static DateTime ExhaustionInside(
        ForecastSegment segment,
        decimal share,
        CostForecastFrame frame
    )
    {
        var ticks = (long)Math.Ceiling((decimal)(segment.EndUtc - segment.StartUtc).Ticks * share);
        var at = segment.StartUtc.AddTicks(ticks);
        return at < frame.PeriodEndUtc ? at : frame.PeriodEndUtc;
    }
}
