using System.Globalization;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Preview;

public sealed class PreviewBudgetReader(
    AppDbContext db,
    IOptions<CostOptions> options,
    IProjectPolicyProvider policies,
    TimeProvider time
) : IPreviewBudgetReader
{
    public async Task<IReadOnlyList<string>> WarningsAsync(
        Guid projectId,
        decimal estimatedMax,
        int runs,
        CancellationToken ct
    )
    {
        var warnings = new List<string>();
        var o = options.Value;
        var settings = await policies.GetEffectiveAsync(projectId, ct);
        if (!o.Enabled)
        {
            warnings.Add("Budget enforcement is disabled; estimates are advisory.");
            return warnings;
        }
        var limits = o.Budgets;
        var now = time.GetUtcNow().UtcDateTime;
        var costs =
            from run in db.AgentRuns
            join work in db.WorkRequests on run.WorkRequestId equals work.Id
            where work.ProjectId == projectId
            select new { run.StartedUtc, run.CostUsd };
        var daySpent = await costs
            .Where(x => x.StartedUtc >= now.Date)
            .SumAsync(x => x.CostUsd ?? 0, ct);
        var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var monthSpent = await costs
            .Where(x => x.StartedUtc >= month)
            .SumAsync(x => x.CostUsd ?? 0, ct);
        var day = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var monthKey = now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var counters = await db
            .Budgets.AsNoTracking()
            .Where(x =>
                x.ProjectId == projectId
                && (
                    (x.Scope == BudgetScope.Day && x.ScopeKey == day)
                    || (x.Scope == BudgetScope.Month && x.ScopeKey == monthKey)
                )
            )
            .ToListAsync(ct);
        decimal Used(BudgetScope scope, decimal actual)
        {
            var b = counters.SingleOrDefault(x => x.Scope == scope);
            return b == null
                ? actual
                : Math.Max(actual, b.SpentUsd) + (b.ReservedUntilUtc > now ? b.ReservedUsd : 0);
        }
        var monthly = limits.PerMonthUsd;
        if (settings.MonthlyBudgetUsd is { } cap)
            monthly = monthly is { } system ? Math.Min(system, cap) : cap;
        if (limits.PerRequestUsd is { } req && estimatedMax > req)
            warnings.Add("Estimated execution maximum exceeds per-request budget.");
        if (limits.PerDayUsd is { } daily && Used(BudgetScope.Day, daySpent) + estimatedMax > daily)
            warnings.Add("Estimated execution maximum exceeds remaining daily budget.");
        if (
            monthly is { } monthlyCap
            && Used(BudgetScope.Month, monthSpent) + estimatedMax > monthlyCap
        )
            warnings.Add("Estimated execution maximum exceeds remaining monthly budget.");
        if (limits.MaxRunsPerRequest is { } max && runs > max)
            warnings.Add("Expected run count exceeds per-request run limit.");
        if (limits.MaxRunsPerDay is { } dayMax)
        {
            var count = await costs.CountAsync(x => x.StartedUtc >= now.Date, ct);
            if (
                Math.Max(count, counters.FirstOrDefault(x => x.Scope == BudgetScope.Day)?.Runs ?? 0)
                    + runs
                > dayMax
            )
                warnings.Add("Expected run count exceeds remaining daily run limit.");
        }
        return warnings;
    }
}
