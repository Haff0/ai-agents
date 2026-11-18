using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Preview;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Application.Features.Plans;

/// <param name="MinutesCriticalMin">Đường găng theo cận dưới, bỏ qua giới hạn song song.</param>
/// <param name="MinutesWallMax">Thời gian thực tế tối đa khi chỉ chạy <c>MaxParallel</c> package cùng lúc.</param>
public sealed record PlanEstimate(
    IReadOnlyList<PreviewPackage> Packages,
    decimal CostMin,
    decimal CostMax,
    int ExpectedRuns,
    int MinutesCriticalMin,
    int MinutesCriticalMax,
    int MinutesWallMax,
    int MaxParallel,
    IReadOnlyList<string> Warnings
)
{
    /// <summary>Nhãn bắt buộc: số liệu là ước tính (dải ±40%), không phải chi phí thật.</summary>
    public string Label => "estimate (±40%)";
}

public sealed class PlanBudgetException(string message) : Exception(message);

/// <summary>
/// Ước tính chi phí, thời gian và số lượt cho cả DAG (plan 055 phase 7). Chỉ đọc: không gọi AI, không giữ chỗ ngân sách.
/// </summary>
public sealed class PlanEstimator(
    CostEstimator costs,
    IPreviewRouter router,
    IPreviewBudgetReader? budgetReader = null
)
{
    public async Task<PlanEstimate> EstimateAsync(
        IReadOnlyList<WorkPackage> packages,
        ProjectRoutingPolicy? policy,
        int maxParallel,
        Guid projectId,
        decimal? budgetUsd,
        int? maxRuns,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(packages);
        if (packages.Count == 0)
            throw new ArgumentException("A plan needs at least one package.", nameof(packages));
        maxParallel = Math.Clamp(maxParallel, 1, 16);

        var rows = new List<PreviewPackage>();
        foreach (var p in packages)
        {
            var effective = policy;
            if (p.Cli is { } cli)
            {
                if (
                    policy?.AllowedClis != null
                    && !policy.AllowedClis.Contains(cli, StringComparer.OrdinalIgnoreCase)
                )
                    throw new RoutingPolicyException(
                        "Package CLI is not allowed by project policy."
                    );
                effective = new ProjectRoutingPolicy([cli], policy?.AllowedModels, policy?.MaxTier);
            }

            var floor = PackageRoles.MinTier(p.Role);
            if (Enum.TryParse<ModelTier>(p.Tier, out var declared) && Enum.IsDefined(declared))
                floor = (ModelTier)Math.Max((int)floor, (int)declared);
            var route = router.Preview(
                new(p.Title, p.Body, p.FilesScope, Policy: effective),
                floor
            );
            rows.Add(
                costs.Estimate(
                    p.Id,
                    p.Title,
                    p.Body,
                    p.FilesScope,
                    p.DependsOn,
                    effective,
                    route,
                    p.Candidates
                )
            );
        }

        var byId = packages.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var reviewed = (WorkPackage p) => PackageRoles.RequiresReview(p.Role) ? 2 : 1;
        var runs = packages.Sum(p => reviewed(p) * Math.Clamp(p.Candidates, 1, 3));
        var costMin = rows.Sum(r => r.EstimatedCostMin * reviewed(byId[r.Id]));
        var costMax = rows.Sum(r => r.EstimatedCostMax * reviewed(byId[r.Id]));

        var minutesMin = rows.ToDictionary(
            r => r.Id,
            r => r.EstimatedMinutesMin,
            StringComparer.Ordinal
        );
        var minutesMax = rows.ToDictionary(
            r => r.Id,
            r => r.EstimatedMinutesMax,
            StringComparer.Ordinal
        );
        var warnings = new List<string>
        {
            "Figures are estimates (±40%) for initial implementation and review only; retries, repair and tier escalation are excluded.",
        };
        if (maxRuns is > 0 && maxRuns < runs)
            warnings.Add(
                $"Expected {runs} implementation/review runs exceed the run limit of {maxRuns}."
            );
        if (budgetUsd is > 0 && costMax > budgetUsd)
            warnings.Add(
                $"The upper cost estimate ({costMax:0.####} USD) exceeds the plan run budget ({budgetUsd:0.####} USD); the run would pause when the budget is exhausted."
            );

        if (budgetReader is not null)
        {
            try
            {
                warnings.AddRange(
                    await budgetReader
                        .WarningsAsync(projectId, costMax, runs, ct)
                        .ConfigureAwait(false)
                );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add(
                    "Current project budget state could not be read; admission is rechecked at run time."
                );
            }
        }

        return new PlanEstimate(
            rows,
            Math.Round(costMin, 6),
            Math.Round(costMax, 6),
            runs,
            CriticalPath(packages, minutesMin),
            CriticalPath(packages, minutesMax),
            Wall(packages, minutesMax, maxParallel),
            maxParallel,
            warnings
        );
    }

    /// <summary>Hạn mức của PlanRun là bắt buộc và không vượt hạn mức tháng của project.</summary>
    public static void ValidateBudget(decimal? budgetUsd, int? maxRuns, decimal? projectMonthlyUsd)
    {
        if (budgetUsd is not > 0)
            throw new PlanBudgetException("A positive USD budget is required for a plan run.");
        if (maxRuns is not > 0)
            throw new PlanBudgetException("A positive run limit is required for a plan run.");
        if (projectMonthlyUsd is { } quota && budgetUsd > quota)
            throw new PlanBudgetException(
                $"The plan run budget ({budgetUsd} USD) exceeds the project monthly budget ({quota} USD)."
            );
    }

    private static int CriticalPath(
        IReadOnlyList<WorkPackage> packages,
        Dictionary<string, int> minutes
    )
    {
        var finish = new Dictionary<string, int>(StringComparer.Ordinal);
        var byId = packages.ToDictionary(p => p.Id, StringComparer.Ordinal);
        int Finish(string id, HashSet<string> visiting)
        {
            if (finish.TryGetValue(id, out var known))
                return known;
            if (!byId.TryGetValue(id, out var p) || !visiting.Add(id))
                return 0;
            var start = p.DependsOn.Select(d => Finish(d, visiting)).DefaultIfEmpty(0).Max();
            visiting.Remove(id);
            return finish[id] = start + minutes.GetValueOrDefault(id);
        }
        return packages.Select(p => Finish(p.Id, [])).Max();
    }

    /// <summary>Xếp lịch tham lam theo thứ tự id với tối đa <paramref name="maxParallel"/> package cùng lúc.</summary>
    private static int Wall(
        IReadOnlyList<WorkPackage> packages,
        Dictionary<string, int> minutes,
        int maxParallel
    )
    {
        var done = new Dictionary<string, int>(StringComparer.Ordinal);
        var pending = packages.OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
        var slots = new int[maxParallel];
        var guard = 0;
        while (pending.Count > 0 && guard++ < 10_000)
        {
            var ready = pending.FirstOrDefault(p => p.DependsOn.All(done.ContainsKey));
            if (ready is null)
                break; // phụ thuộc vòng hoặc thiếu: DAG sẽ bị bộ kiểm chặn trước đó
            var depsDone = ready.DependsOn.Select(d => done[d]).DefaultIfEmpty(0).Max();
            var slot = Array.IndexOf(slots, slots.Min());
            var start = Math.Max(slots[slot], depsDone);
            slots[slot] = done[ready.Id] = start + minutes.GetValueOrDefault(ready.Id);
            pending.Remove(ready);
        }
        return done.Count == 0 ? 0 : done.Values.Max();
    }
}
