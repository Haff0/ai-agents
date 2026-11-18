using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Cost;

internal readonly record struct HourTotals(
    int Runs,
    int PricedRuns,
    decimal CostUsd,
    decimal TriageCostUsd
);

/// <summary>Chỉ mục rollup giờ và mốc thời gian dùng chung cho các luật; dựng một lần, chỉ đọc.</summary>
internal sealed class AnomalyContext
{
    private readonly Dictionary<(DateTime Hour, string Source), decimal> _sourceCost = new();
    private readonly Dictionary<DateTime, HourTotals> _totals = new();

    public AnomalyInput Input { get; }
    public CostAnomalyOptions Options { get; }

    /// <summary>Đầu giờ hiện tại: cũng là cuối giờ vừa đóng được đánh giá.</summary>
    public DateTime HourEndUtc { get; }
    public DateTime HourStartUtc => HourEndUtc.AddHours(-1);

    public AnomalyContext(AnomalyInput input, CostAnomalyOptions options)
    {
        Input = input;
        Options = options;
        HourEndUtc = FloorToHour(input.NowUtc);
        foreach (var row in input.Hourly.Where(IsInsideWindow))
            Add(row);
    }

    public static DateTime FloorToHour(DateTime utc) =>
        new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerHour, DateTimeKind.Utc);

    /// <summary>Cùng giờ-trong-ngày của 14 ngày trước, từ gần tới xa.</summary>
    public IEnumerable<DateTime> BaselineHours =>
        Enumerable
            .Range(1, CostAnomalyOptions.BaselineDays)
            .Select(back => HourStartUtc.AddDays(-back));

    public IEnumerable<string> Sources =>
        _sourceCost.Keys.Select(key => key.Source).Distinct().Order(StringComparer.Ordinal);

    public decimal SourceCost(string source, DateTime hour) =>
        _sourceCost.GetValueOrDefault((hour, source));

    public HourTotals Totals(DateTime hour) => _totals.GetValueOrDefault(hour);

    /// <summary>Dòng chi lớn nhất của nguồn trong giờ, hòa thì theo nhãn để kết quả xác định.</summary>
    public AnomalyHourlyRow? TopRow(string source, DateTime hour) =>
        Input
            .Hourly.Where(row => row.HourUtc == hour && row.TriggerSource == source)
            .OrderByDescending(row => row.CostUsd)
            .ThenBy(row => row.Model, StringComparer.Ordinal)
            .ThenBy(row => row.Tier, StringComparer.Ordinal)
            .ThenBy(row => row.Cli, StringComparer.Ordinal)
            .FirstOrDefault();

    private bool IsInsideWindow(AnomalyHourlyRow row) =>
        row.HourUtc < HourEndUtc
        && row.HourUtc >= HourEndUtc.AddHours(-1).AddDays(-CostAnomalyOptions.BaselineDays);

    private void Add(AnomalyHourlyRow row)
    {
        var key = (row.HourUtc, row.TriggerSource);
        _sourceCost[key] = _sourceCost.GetValueOrDefault(key) + row.CostUsd;
        var totals = _totals.GetValueOrDefault(row.HourUtc);
        _totals[row.HourUtc] = new(
            totals.Runs + row.Runs,
            totals.PricedRuns + row.PricedRuns,
            totals.CostUsd + row.CostUsd,
            totals.TriageCostUsd
                + (row.TriggerSource == RunTriggerSources.Triage ? row.CostUsd : 0m)
        );
    }
}

/// <summary>Thống kê robust thuần decimal; mọi hàm xác định và không phụ thuộc thứ tự đầu vào.</summary>
internal static class AnomalyStats
{
    public const decimal MadToSigma = 1.4826m;

    public static decimal Median(IReadOnlyCollection<decimal> values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    public static decimal Mad(IReadOnlyCollection<decimal> values, decimal median) =>
        Median(values.Select(value => Math.Abs(value - median)).ToArray());

    /// <summary>Nearest-rank: index = ceil(p*N/100) - 1 bằng số nguyên.</summary>
    public static decimal NearestRank(IReadOnlyCollection<decimal> values, int percent)
    {
        var sorted = values.Order().ToArray();
        return sorted[(percent * sorted.Length + 99) / 100 - 1];
    }

    public static decimal Round(decimal value) => Math.Round(value, 6, MidpointRounding.ToEven);
}
