using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Cost;

namespace Hrm.Application.Features.Cost;

/// <summary>
/// Luật dựa trực tiếp trên AgentRun gần đây, không cần marker rollup: vòng lặp thử lại (b) và run đơn lẻ đắt bất thường (c).
/// </summary>
internal static class AnomalyRunRules
{
    private const int Percentile = 99;
    private const decimal CriticalRunMultiple = 2m;

    public static IEnumerable<CostAnomalyFinding> Detect(AnomalyContext context) =>
        RetryLoops(context).Concat(ExpensiveRuns(context));

    private static IEnumerable<CostAnomalyFinding> RetryLoops(AnomalyContext c)
    {
        var from = c.Input.NowUtc.AddMinutes(-c.Options.RetryWindowMinutes);
        return c
            .Input.RecentRuns.Where(run =>
                run.StartedUtc >= from && run.StartedUtc <= c.Input.NowUtc
            )
            .GroupBy(run => run.WorkRequestId)
            .Where(group => group.Count() >= c.Options.RetryRunThreshold)
            .OrderBy(group => group.Key.ToString("N"), StringComparer.Ordinal)
            .Select(group => RetryFinding(c, group.Key, group.ToList()));
    }

    private static CostAnomalyFinding RetryFinding(
        AnomalyContext c,
        Guid workRequestId,
        List<AnomalyRunRow> runs
    )
    {
        var threshold = c.Options.RetryRunThreshold;
        var knownCost = runs.Where(run => run.CostUsd is not null).Sum(run => run.CostUsd!.Value);
        return new()
        {
            Rule = CostAnomalyRules.RetryLoop,
            SubjectKey = workRequestId.ToString("D"),
            WindowStartUtc = c.HourEndUtc,
            Severity =
                runs.Count >= threshold * 2
                    ? CostAnomalySeverities.Critical
                    : CostAnomalySeverities.Warning,
            Observed = runs.Count,
            Baseline = threshold,
            Ratio = AnomalyStats.Round((decimal)runs.Count / threshold),
            ExplainJson = AnomalyHourlyRules.Explain(
                c,
                CostAnomalyRules.RetryLoop,
                new
                {
                    runs = runs.Count,
                    windowMinutes = c.Options.RetryWindowMinutes,
                    knownCostUsd = AnomalyStats.Round(knownCost),
                    unit = "runs_per_work_request",
                }
            ),
        };
    }

    private sealed record ModelTier(string Model, string Tier);

    private static IEnumerable<CostAnomalyFinding> ExpensiveRuns(AnomalyContext c)
    {
        var p99ByGroup = BaselineP99(c);
        var from = c.Input.NowUtc.AddMinutes(-c.Options.RetryWindowMinutes);
        foreach (
            var run in c.Input.RecentRuns.OrderBy(
                run => run.RunId.ToString("N"),
                StringComparer.Ordinal
            )
        )
        {
            if (
                run.CostUsd is not { } cost
                || run.StartedUtc < from
                || run.StartedUtc > c.Input.NowUtc
            )
                continue;
            if (
                p99ByGroup.TryGetValue(new(run.Model, run.Tier), out var p99)
                && IsExpensive(c, cost, p99.Value)
            )
                yield return ExpensiveFinding(c, run, new(cost, p99));
        }
    }

    private sealed record P99Stat(decimal Value, int Samples);

    private static Dictionary<ModelTier, P99Stat> BaselineP99(AnomalyContext c) =>
        c
            .Input.BaselineSamples.GroupBy(sample => new ModelTier(sample.Model, sample.Tier))
            .Where(group => group.Count() >= c.Options.MinSamples)
            .ToDictionary(
                group => group.Key,
                group => new P99Stat(
                    AnomalyStats.NearestRank(
                        group.Select(sample => sample.CostUsd).ToArray(),
                        Percentile
                    ),
                    group.Count()
                )
            );

    private static bool IsExpensive(AnomalyContext c, decimal cost, decimal p99) =>
        cost > p99 && cost >= c.Options.MinSingleRunUsd;

    private sealed record RunCost(decimal Cost, P99Stat Baseline);

    private static CostAnomalyFinding ExpensiveFinding(
        AnomalyContext c,
        AnomalyRunRow run,
        RunCost cost
    )
    {
        var ratio =
            cost.Baseline.Value > 0
                ? AnomalyStats.Round(cost.Cost / cost.Baseline.Value)
                : (decimal?)null;
        return new()
        {
            Rule = CostAnomalyRules.ExpensiveRun,
            SubjectKey = run.RunId.ToString("D"),
            WindowStartUtc = AnomalyContext.FloorToHour(run.StartedUtc),
            Severity =
                ratio >= CriticalRunMultiple
                    ? CostAnomalySeverities.Critical
                    : CostAnomalySeverities.Warning,
            Observed = AnomalyStats.Round(cost.Cost),
            Baseline = AnomalyStats.Round(cost.Baseline.Value),
            Ratio = ratio,
            ExplainJson = AnomalyHourlyRules.Explain(
                c,
                CostAnomalyRules.ExpensiveRun,
                new
                {
                    model = run.Model,
                    tier = run.Tier,
                    baselineSamples = cost.Baseline.Samples,
                    percentile = "p99_nearest_rank",
                    unit = "usd_per_run",
                }
            ),
        };
    }
}
