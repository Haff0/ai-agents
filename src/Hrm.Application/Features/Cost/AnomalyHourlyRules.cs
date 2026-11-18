using System.Text.Json;
using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Cost;

/// <summary>
/// Luật dựa trên rollup giờ: chi theo nguồn (a), chi phí chưa định giá (d), tỉ trọng triage (e).
/// So giờ vừa đóng với cùng giờ-trong-ngày của 14 ngày trước.
/// </summary>
internal static class AnomalyHourlyRules
{
    private const decimal MinShare = 0.5m;
    private const decimal MinShareIncrease = 0.4m;
    private const int MinBaselineSamples = 5;
    private const decimal CriticalRatio = 10m;
    private const string UnpricedSubject = "unpriced";

    public static IEnumerable<CostAnomalyFinding> Detect(AnomalyContext context) =>
        SourceSpend(context).Concat(UnpricedSpike(context)).Concat(TriageShare(context));

    private static IEnumerable<CostAnomalyFinding> SourceSpend(AnomalyContext c)
    {
        foreach (var source in c.Sources)
        {
            var observed = c.SourceCost(source, c.HourStartUtc);
            var baseline = c.BaselineHours.Select(hour => c.SourceCost(source, hour)).ToArray();
            var finding = EvaluateSource(c, source, new(observed, baseline));
            if (finding is not null)
                yield return finding;
        }
    }

    private sealed record SourceSeries(decimal Observed, decimal[] Baseline);

    private static CostAnomalyFinding? EvaluateSource(
        AnomalyContext c,
        string source,
        SourceSeries series
    )
    {
        var options = c.Options;
        if (series.Observed < options.MinHourlyUsd)
            return null;
        var median = AnomalyStats.Median(series.Baseline);
        if (median == 0)
            return series.Observed >= options.NewSourceMinUsd
                ? SpendFinding(c, source, series.Observed, median)
                : null;
        return IsRatioAnomaly(options, series, median)
            ? SpendFinding(c, source, series.Observed, median)
            : null;
    }

    private static bool IsRatioAnomaly(
        CostAnomalyOptions options,
        SourceSeries series,
        decimal median
    )
    {
        var delta = series.Observed - median;
        if (delta < options.MinDeltaUsd || series.Observed < median * options.EffectiveMinRatio)
            return false;
        var mad = AnomalyStats.Mad(series.Baseline, median);
        return mad == 0 || delta / (AnomalyStats.MadToSigma * mad) >= options.EffectiveZThreshold;
    }

    private static CostAnomalyFinding SpendFinding(
        AnomalyContext c,
        string source,
        decimal observed,
        decimal median
    )
    {
        var ratio = median > 0 ? AnomalyStats.Round(observed / median) : (decimal?)null;
        var top = c.TopRow(source, c.HourStartUtc);
        return new()
        {
            Rule = CostAnomalyRules.SourceSpend,
            SubjectKey = source,
            WindowStartUtc = c.HourStartUtc,
            Severity =
                ratio >= CriticalRatio
                    ? CostAnomalySeverities.Critical
                    : CostAnomalySeverities.Warning,
            Observed = AnomalyStats.Round(observed),
            Baseline = AnomalyStats.Round(median),
            Ratio = ratio,
            ExplainJson = Explain(
                c,
                CostAnomalyRules.SourceSpend,
                new
                {
                    source,
                    unit = "usd_per_hour",
                    topModel = top?.Model,
                    topTier = top?.Tier,
                    topCli = top?.Cli,
                }
            ),
        };
    }

    private static IEnumerable<CostAnomalyFinding> UnpricedSpike(AnomalyContext c)
    {
        var current = c.Totals(c.HourStartUtc);
        if (current.Runs < c.Options.MinRuns)
            yield break;
        var observed = (decimal)(current.Runs - current.PricedRuns) / current.Runs;
        var baseline = BaselineShares(
            c,
            totals =>
                totals.Runs > 0 ? (decimal)(totals.Runs - totals.PricedRuns) / totals.Runs : null
        );
        if (
            baseline.Length >= MinBaselineSamples
            && IsShareAnomaly(observed, AnomalyStats.Median(baseline))
        )
            yield return ShareFinding(
                c,
                CostAnomalyRules.UnpricedSpike,
                UnpricedSubject,
                new(observed, AnomalyStats.Median(baseline))
            );
    }

    private static IEnumerable<CostAnomalyFinding> TriageShare(AnomalyContext c)
    {
        var current = c.Totals(c.HourStartUtc);
        if (current.CostUsd < c.Options.MinHourlyUsd)
            yield break;
        var observed = current.TriageCostUsd / current.CostUsd;
        var baseline = BaselineShares(
            c,
            totals => totals.CostUsd > 0 ? totals.TriageCostUsd / totals.CostUsd : null
        );
        if (
            baseline.Length >= MinBaselineSamples
            && IsShareAnomaly(observed, AnomalyStats.Median(baseline))
        )
            yield return ShareFinding(
                c,
                CostAnomalyRules.TriageShare,
                RunTriggerSources.Triage,
                new(observed, AnomalyStats.Median(baseline))
            );
    }

    private static decimal[] BaselineShares(AnomalyContext c, Func<HourTotals, decimal?> share) =>
        c.BaselineHours.Select(hour => share(c.Totals(hour))).OfType<decimal>().ToArray();

    private static bool IsShareAnomaly(decimal observed, decimal median) =>
        observed >= MinShare && observed - median >= MinShareIncrease;

    private sealed record ShareSeries(decimal Observed, decimal Median);

    private static CostAnomalyFinding ShareFinding(
        AnomalyContext c,
        string rule,
        string subject,
        ShareSeries series
    ) =>
        new()
        {
            Rule = rule,
            SubjectKey = subject,
            WindowStartUtc = c.HourStartUtc,
            Severity = CostAnomalySeverities.Warning,
            Observed = AnomalyStats.Round(series.Observed),
            Baseline = AnomalyStats.Round(series.Median),
            Ratio = null,
            ExplainJson = Explain(c, rule, new { unit = "share_of_hour", subject }),
        };

    internal static string Explain(AnomalyContext c, string rule, object detail) =>
        JsonSerializer.Serialize(
            new
            {
                rule,
                hourUtc = c.HourStartUtc,
                baselineDays = CostAnomalyOptions.BaselineDays,
                sensitivity = c.Options.Sensitivity,
                algorithm = CostAnomalyOptions.AlgorithmVersion,
                detail,
            }
        );
}
