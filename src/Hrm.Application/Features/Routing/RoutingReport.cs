using Hrm.Application.Features.Cost;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Routing;

public sealed record TierStats(
    string Tier,
    int Runs,
    int Succeeded,
    int Failed,
    double SuccessRate
);

/// <summary>Thống kê theo nguồn của quyết định ban đầu (Rule | Triage | Fallback | Manual).</summary>
public sealed record SourceStats(
    string Source,
    int Episodes,
    int Succeeded,
    int Escalated,
    int RecoveredByEscalation,
    int Unresolved,
    double UnderTriageRate
);

public sealed record TriageStats(
    int Episodes,
    int ParseFailures,
    double ParseFailureRate,
    double? MeanConfidence,
    double MeanRoutingMs,
    double MeanRunMs,
    double CostRatio,
    double CostTarget,
    bool CostWithinTarget,
    string CostBasis = "duration-estimate",
    bool CostMeasured = false,
    decimal? TriageCostUsd = null,
    decimal? RunCostUsd = null
);

/// <summary>Một episode mà tier ban đầu thất bại nhưng tier cao hơn thành công: ứng viên "triage sai" để rà soát.</summary>
public sealed record UnderTriagedCase(
    Guid WorkRequestId,
    string FirstTier,
    string FinalTier,
    string FirstSource,
    string? FirstFailureKind,
    int? TriageComplexity,
    double? TriageConfidence
);

public sealed record RoutingReport(
    DateTime GeneratedUtc,
    DateTime? SinceUtc,
    int Runs,
    int PendingRuns,
    int CancelledRuns,
    int Episodes,
    int EscalatedEpisodes,
    double EscalationRate,
    int RecoveredByEscalation,
    int Unresolved,
    double UnderTriageRate,
    IReadOnlyList<SourceStats> BySource,
    IReadOnlyList<TierStats> ByTier,
    TriageStats Triage,
    IReadOnlyList<UnderTriagedCase> UnderTriagedCases
);

/// <summary>
/// Tính báo cáo hiệu chỉnh triage từ <see cref="RoutingDecisionLog"/>.
/// <para>
/// Một <i>episode</i> là chuỗi run của một lần thực thi: log có EscalationIndex = 0 và (nếu có) log leo thang liền sau nó.
/// Chỉ episode đã kết thúc (run cuối Succeeded/Failed) được tính; Pending và Cancelled bị loại khỏi tỷ lệ.
/// </para>
/// <para>
/// <b>Triage sai (under-triage)</b> = episode có run đầu thất bại nhưng run ở tier cao hơn thành công.
/// <c>UnderTriageRate</c> = số episode như vậy / số episode đã kết thúc (cả tổng thể lẫn theo nguồn quyết định).
/// Đây là ước lượng: không đo được "chọn tier cao hơn mức cần" vì run thành công không cho biết tier thấp hơn có đủ không.
/// </para>
/// <para>
/// Build giữ tỷ lệ thời gian cho mẫu offline cũ; API gọi WithUsdCosts để dùng USD đã ghi trên AgentRun.
/// CostMeasured=false khi thiếu dữ liệu giá/usage hoặc chưa có triage được ghi nhận. Mục tiêu theo plan 002: &lt; 5%.
/// </para>
/// </summary>
public static class RoutingReportBuilder
{
    public const double CostTargetRatio = 0.05;
    private const int MaxCases = 20;

    public static RoutingReport WithUsdCosts(RoutingReport report, IEnumerable<CostRunRow> rows)
    {
        var data = rows.ToList();
        var triage = data.Where(r => r.PackageId == "$triage").ToList();
        var execution = data.Where(r => r.PackageId != "$triage").ToList();
        var measured =
            triage.Count > 0
            && execution.Count > 0
            && data.All(r => r.CostUsd is not null && r.UsageSource is "cli" or "result");
        var triageUsd = triage.Sum(r => r.CostUsd ?? 0m);
        var runUsd = execution.Sum(r => r.CostUsd ?? 0m);
        measured &= runUsd > 0;
        var ratio = measured ? (double)(triageUsd / runUsd) : 0;
        return report with
        {
            Triage = report.Triage with
            {
                CostRatio = ratio,
                CostBasis = "usd",
                CostMeasured = measured,
                CostWithinTarget = measured && ratio < CostTargetRatio,
                TriageCostUsd =
                    triage.Count > 0 && triage.All(r => r.CostUsd is not null) ? triageUsd : null,
                RunCostUsd =
                    execution.Count > 0 && execution.All(r => r.CostUsd is not null)
                        ? runUsd
                        : null,
            },
        };
    }

    public static RoutingReport Build(
        IEnumerable<RoutingDecisionLog> logs,
        DateTime? sinceUtc = null,
        DateTime? nowUtc = null
    )
    {
        var all = logs.ToList();
        var finished = all.Where(l =>
                l.Outcome is RoutingOutcome.Succeeded or RoutingOutcome.Failed
            )
            .ToList();
        var pending = all.Count(l => l.Outcome == RoutingOutcome.Pending);
        var cancelled = all.Count(l => l.Outcome == RoutingOutcome.Cancelled);

        var episodes = BuildEpisodes(all)
            .Where(e => e[^1].Outcome is RoutingOutcome.Succeeded or RoutingOutcome.Failed)
            .ToList();

        var escalated = episodes.Count(e => e.Count > 1);
        var recovered = episodes.Where(IsRecovered).ToList();
        var unresolved = episodes.Count(e => e[^1].Outcome == RoutingOutcome.Failed);

        var bySource = episodes
            .GroupBy(e => e[0].Source)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var n = g.Count();
                var rec = g.Count(IsRecovered);
                return new SourceStats(
                    g.Key,
                    n,
                    g.Count(e => e[^1].Outcome == RoutingOutcome.Succeeded),
                    g.Count(e => e.Count > 1),
                    rec,
                    g.Count(e => e[^1].Outcome == RoutingOutcome.Failed),
                    Ratio(rec, n)
                );
            })
            .ToList();

        var byTier = finished
            .GroupBy(l => l.Tier)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var ok = g.Count(l => l.Outcome == RoutingOutcome.Succeeded);
                return new TierStats(g.Key, g.Count(), ok, g.Count() - ok, Ratio(ok, g.Count()));
            })
            .ToList();

        return new RoutingReport(
            nowUtc ?? DateTime.UtcNow,
            sinceUtc,
            finished.Count,
            pending,
            cancelled,
            episodes.Count,
            escalated,
            Ratio(escalated, episodes.Count),
            recovered.Count,
            unresolved,
            Ratio(recovered.Count, episodes.Count),
            bySource,
            byTier,
            BuildTriageStats(episodes),
            recovered
                .Take(MaxCases)
                .Select(e => new UnderTriagedCase(
                    e[0].WorkRequestId,
                    e[0].Tier,
                    e[^1].Tier,
                    e[0].Source,
                    e[0].FailureKind,
                    e[0].TriageComplexity,
                    e[0].TriageConfidence
                ))
                .ToList()
        );
    }

    private static TriageStats BuildTriageStats(List<List<RoutingDecisionLog>> episodes)
    {
        if (episodes.Count == 0)
            return new TriageStats(0, 0, 0, null, 0, 0, 0, CostTargetRatio, true);

        var parseFailures = episodes.Count(e => !e[0].TriageParsed);
        var confidences = episodes
            .Where(e => e[0].TriageConfidence is not null)
            .Select(e => e[0].TriageConfidence!.Value)
            .ToList();
        var meanRouting = episodes.Average(e => (double)e[0].RoutingDurationMs);
        var meanRun = episodes.Average(e => (double)e.Sum(l => l.RunDurationMs ?? 0));
        var ratio = meanRun > 0 ? meanRouting / meanRun : 0;

        return new TriageStats(
            episodes.Count,
            parseFailures,
            Ratio(parseFailures, episodes.Count),
            confidences.Count > 0 ? confidences.Average() : null,
            meanRouting,
            meanRun,
            ratio,
            CostTargetRatio,
            ratio < CostTargetRatio
        );
    }

    private static bool IsRecovered(List<RoutingDecisionLog> episode) =>
        episode.Count > 1
        && episode[0].Outcome == RoutingOutcome.Failed
        && episode[^1].Outcome == RoutingOutcome.Succeeded;

    private static List<List<RoutingDecisionLog>> BuildEpisodes(
        IEnumerable<RoutingDecisionLog> logs
    )
    {
        var result = new List<List<RoutingDecisionLog>>();
        foreach (var group in logs.GroupBy(l => l.WorkRequestId))
        {
            List<RoutingDecisionLog>? current = null;
            foreach (var log in group.OrderBy(l => l.CreatedUtc).ThenBy(l => l.EscalationIndex))
            {
                if (current is null || log.EscalationIndex == 0)
                {
                    current = new List<RoutingDecisionLog>();
                    result.Add(current);
                }
                current.Add(log);
            }
        }
        return result;
    }

    private static double Ratio(int part, int whole) => whole == 0 ? 0 : (double)part / whole;
}
