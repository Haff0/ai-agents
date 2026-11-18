using System.Globalization;
using Hrm.Application.Features.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Cost;

public sealed class EfCostReportQueries : ICostReportQueries
{
    private readonly AppDbContext _db;

    public EfCostReportQueries(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<CostRunRow>> ListRunsAsync(
        CostRunFilter filter,
        CancellationToken ct
    )
    {
        var query =
            from r in _db.AgentRuns.AsNoTracking()
            join w in _db.WorkRequests.AsNoTracking() on r.WorkRequestId equals w.Id
            where r.StartedUtc >= filter.FromUtc && r.StartedUtc < filter.ToUtc
            select new
            {
                r.Id,
                r.WorkRequestId,
                w.ProjectId,
                r.Cli,
                r.Model,
                r.Tier,
                r.PlanId,
                r.StartedUtc,
                r.Status,
                r.InputTokens,
                r.OutputTokens,
                r.CostUsd,
                r.UsageSource,
                r.PackageId,
            };

        if (filter.ProjectIds is not null)
        {
            var projects = filter.ProjectIds.ToArray();
            query = query.Where(x => projects.Contains(x.ProjectId));
        }

        var requestId = filter.WorkRequestId;
        var plan = filter.PlanId;

        // Request đơn lẻ chưa có plan id được gọi là "WR-<id>" (khớp PackageId): lọc theo WorkRequestId.
        if (
            !string.IsNullOrWhiteSpace(plan)
            && plan.StartsWith("WR-", StringComparison.Ordinal)
            && Guid.TryParseExact(plan.AsSpan(3), "N", out var embedded)
        )
        {
            requestId = embedded;
            plan = null;
        }

        if (requestId is { } id)
            query = query.Where(x => x.WorkRequestId == id);
        if (!string.IsNullOrWhiteSpace(plan))
            query = query.Where(x => x.PlanId == plan);

        var take = Math.Clamp(filter.MaxRows, 1, 200_000) + 1;
        var rows = await query
            .OrderBy(x => x.StartedUtc)
            .ThenBy(x => x.Id)
            .Take(take)
            .ToListAsync(ct);

        return rows.Select(x => new CostRunRow(
                x.Id,
                x.WorkRequestId,
                x.ProjectId,
                x.Cli,
                x.Model,
                x.Tier,
                x.PlanId,
                x.StartedUtc,
                x.Status.ToString(),
                x.InputTokens,
                x.OutputTokens,
                x.CostUsd,
                x.UsageSource,
                x.PackageId
            ))
            .ToList();
    }
}
