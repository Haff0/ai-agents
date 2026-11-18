using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Cost;

public sealed record CostAnomalyTenantSession(AppDbContext Db, ITenantContext Tenant);

public sealed record CostAnomalyRuntime(
    CostAnomalyOptions Options,
    TimeProvider Clock,
    bool AllowInMemoryForTests = false
);

/// <summary>
/// Chỉ projection metadata của đúng một project: marker, rollup giờ, AgentRun gần đây và mẫu chi phí nền.
/// Không đọc prompt, nội dung, người tạo hay secret; đồng hồ nằm trong tham số, không ẩn.
/// </summary>
public sealed class CostAnomalySnapshotReader(
    CostAnomalyTenantSession session,
    CostAnomalyRuntime runtime
)
{
    private readonly record struct Window(DateTime FromUtc, DateTime ToUtc);

    public async Task<AnomalyInput?> ReadAsync(
        Guid tenantId,
        Guid projectId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var hasProject = await session
            .Db.Projects.AsNoTracking()
            .AnyAsync(p => p.Id == projectId && p.TenantId == tenantId, ct);
        if (!hasProject)
            return null;
        var input = new AnomalyInput
        {
            TenantId = tenantId,
            ProjectId = projectId,
            NowUtc = nowUtc,
        };
        var hourDay = FloorToHour(nowUtc).AddHours(-1).Date;
        var days = new Window(hourDay.AddDays(-CostAnomalyOptions.BaselineDays), hourDay);
        return await WithRollupsAsync(input, days, ct);
    }

    private static DateTime FloorToHour(DateTime utc) =>
        new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerHour, DateTimeKind.Utc);

    private async Task<AnomalyInput> WithRollupsAsync(
        AnomalyInput input,
        Window days,
        CancellationToken ct
    )
    {
        var markers = await ReadMarkersAsync(input, days, ct);
        var hourlyEnd = FloorToHour(input.NowUtc);
        var rows = await ReadHourlyAsync(input, new(days.FromUtc, hourlyEnd), ct);
        var exceeded = rows.Count > runtime.Options.MaxRollupRows;
        var kept = exceeded ? [] : rows;
        return (await WithRunsAsync(input, ct)) with
        {
            Hourly = kept,
            Days = exceeded ? [] : BuildDays(markers, kept),
            SourceLimitExceeded = exceeded,
        };
    }

    private async Task<AnomalyInput> WithRunsAsync(AnomalyInput input, CancellationToken ct)
    {
        var recentFrom = input.NowUtc.AddMinutes(-runtime.Options.RetryWindowMinutes);
        var baselineFrom = input.NowUtc.AddDays(-CostAnomalyOptions.BaselineDays);
        return input with
        {
            RecentRuns = await ReadRecentRunsAsync(input, new(recentFrom, input.NowUtc), ct),
            BaselineSamples = await ReadBaselineSamplesAsync(
                input,
                new(baselineFrom, recentFrom),
                ct
            ),
        };
    }

    private Task<List<CostRollupCoverage>> ReadMarkersAsync(
        AnomalyInput input,
        Window days,
        CancellationToken ct
    ) =>
        session
            .Db.CostRollupCoverages.AsNoTracking()
            .Where(x =>
                x.TenantId == input.TenantId && x.DayUtc >= days.FromUtc && x.DayUtc <= days.ToUtc
            )
            .OrderBy(x => x.DayUtc)
            .Take(CostAnomalyOptions.BaselineDays + 2)
            .ToListAsync(ct);

    private async Task<List<AnomalyHourlyRow>> ReadHourlyAsync(
        AnomalyInput input,
        Window range,
        CancellationToken ct
    ) =>
        await session
            .Db.CostRollups.AsNoTracking()
            .Where(x =>
                x.TenantId == input.TenantId
                && x.ProjectId == input.ProjectId
                && x.Granularity == CostRollupGranularities.Hour
                && x.BucketStartUtc >= range.FromUtc
                && x.BucketStartUtc < range.ToUtc
            )
            .OrderBy(x => x.BucketStartUtc)
            .Select(x => new AnomalyHourlyRow
            {
                HourUtc = x.BucketStartUtc,
                TriggerSource = x.TriggerSource,
                Model = x.Model,
                Tier = x.Tier,
                Cli = x.Cli,
                Runs = x.Runs,
                PricedRuns = x.PricedRuns,
                CostUsd = x.CostUsd,
            })
            .Take(runtime.Options.MaxRollupRows + 1)
            .ToListAsync(ct);

    private async Task<List<AnomalyRunRow>> ReadRecentRunsAsync(
        AnomalyInput input,
        Window range,
        CancellationToken ct
    ) =>
        await (
            from r in session.Db.AgentRuns.AsNoTracking()
            join w in session.Db.WorkRequests.AsNoTracking() on r.WorkRequestId equals w.Id
            where
                r.TenantId == input.TenantId
                && w.TenantId == input.TenantId
                && w.ProjectId == input.ProjectId
                && r.StartedUtc >= range.FromUtc
                && r.StartedUtc <= range.ToUtc
            orderby r.StartedUtc descending, r.Id
            select new AnomalyRunRow
            {
                RunId = r.Id,
                WorkRequestId = r.WorkRequestId,
                Model = r.Model,
                Tier = r.Tier,
                StartedUtc = r.StartedUtc,
                CostUsd = r.CostUsd,
            }
        )
            .Take(runtime.Options.MaxRecentRuns)
            .ToListAsync(ct);

    private async Task<List<AnomalyCostSample>> ReadBaselineSamplesAsync(
        AnomalyInput input,
        Window range,
        CancellationToken ct
    ) =>
        await (
            from r in session.Db.AgentRuns.AsNoTracking()
            join w in session.Db.WorkRequests.AsNoTracking() on r.WorkRequestId equals w.Id
            where
                r.TenantId == input.TenantId
                && w.TenantId == input.TenantId
                && w.ProjectId == input.ProjectId
                && r.CostUsd != null
                && r.StartedUtc >= range.FromUtc
                && r.StartedUtc < range.ToUtc
            orderby r.StartedUtc descending, r.Id
            select new AnomalyCostSample(r.Model, r.Tier, r.CostUsd!.Value)
        )
            .Take(runtime.Options.MaxBaselineRuns)
            .ToListAsync(ct);

    // Ngày có marker nhưng không có dòng giờ là 0 hợp lệ; dòng giờ không có marker bị bỏ khỏi Days (coverage thiếu).
    private static List<CostForecastDay> BuildDays(
        List<CostRollupCoverage> markers,
        List<AnomalyHourlyRow> rows
    )
    {
        var byDay = rows.ToLookup(row => row.HourUtc.Date);
        return markers
            .Select(marker =>
            {
                var day = byDay[marker.DayUtc].ToList();
                return new CostForecastDay
                {
                    DayUtc = marker.DayUtc,
                    Coverage = CostForecastSnapshotReader.CoverageOf(marker),
                    ReadThroughUtc = marker.ReadThroughUtc,
                    CompletedUtc = marker.CompletedUtc,
                    Runs = day.Sum(row => row.Runs),
                    PricedRuns = day.Sum(row => row.PricedRuns),
                    CostUsd = day.Sum(row => row.CostUsd),
                };
            })
            .ToList();
    }
}
