using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Cost;

/// <summary>Budget, policy và đầu vào forecast đọc trong transaction của caller (cùng snapshot nhất quán).</summary>
public sealed record CostForecastSnapshot(
    Budget Budget,
    CostPolicy? Policy,
    CostForecastInput Input
);

/// <summary>
/// Chỉ projection metadata: marker độ phủ, rollup ngày của đúng project, tồn tại lịch hoạt động.
/// Không đọc prompt, nội dung hay nhãn model/CLI; không dùng đồng hồ ẩn (giờ nằm trong request).
/// </summary>
public sealed class CostForecastSnapshotReader(
    CostForecastTenantSession session,
    CostForecastRuntime runtime
)
{
    private readonly record struct DayRange(DateTime FromUtc, DateTime ToUtc);

    private sealed record RollupRow(
        DateTime BucketStartUtc,
        string TriggerSource,
        int Runs,
        int PricedRuns,
        decimal CostUsd
    );

    public async Task<CostForecastSnapshot?> ReadAsync(
        CostForecastRequest request,
        CancellationToken ct
    )
    {
        var budget = await ReadBudgetAsync(request, ct);
        if (budget is null)
            return null;
        var policy = await ReadPolicyAsync(budget, ct);
        var input = BaseInput(budget, request.NowUtc);
        if (!NeedsData(input))
            return new(budget, policy, input);
        return new(budget, policy, await WithDataAsync(budget, input, ct));
    }

    private async Task<Budget?> ReadBudgetAsync(CostForecastRequest request, CancellationToken ct)
    {
        var tenantId = request.TenantId;
        var budget = await session
            .Db.Budgets.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == request.BudgetId && b.TenantId == tenantId, ct);
        if (budget is null)
            return null;
        var hasProject = await session
            .Db.Projects.AsNoTracking()
            .AnyAsync(p => p.Id == budget.ProjectId && p.TenantId == tenantId, ct);
        return hasProject ? budget : null;
    }

    private async Task<CostPolicy?> ReadPolicyAsync(Budget budget, CancellationToken ct)
    {
        var policies = await session
            .Db.CostPolicies.AsNoTracking()
            .Where(p =>
                p.TenantId == budget.TenantId
                && (p.ProjectId == budget.ProjectId || p.ProjectId == null)
            )
            .Take(3)
            .ToListAsync(ct);
        if (policies.Count > 2 || policies.GroupBy(p => p.ProjectId).Any(g => g.Count() > 1))
            throw new ArgumentException("Conflicting cost policies.");
        // Policy project thay toàn bộ tenant default, kể cả khi bị tắt.
        return policies.FirstOrDefault(p => p.ProjectId == budget.ProjectId)
            ?? policies.FirstOrDefault(p => p.ProjectId is null);
    }

    private static CostForecastInput BaseInput(Budget budget, DateTime nowUtc) =>
        new()
        {
            Scope = budget.Scope,
            ScopeKey = budget.ScopeKey,
            PeriodStartUtc = budget.PeriodStartUtc,
            PeriodEndUtc = budget.PeriodEndUtc,
            LimitUsd = budget.LimitUsd,
            NowUtc = nowUtc,
        };

    // Kỳ đóng hoặc scope không hỗ trợ không cần đọc dữ liệu: forecaster tự trả Skipped.
    private static bool NeedsData(CostForecastInput input) =>
        input.Scope is BudgetScope.Day or BudgetScope.Month
        && input.LimitUsd is > 0
        && input.PeriodStartUtc is { Kind: DateTimeKind.Utc } start
        && input.PeriodEndUtc is { Kind: DateTimeKind.Utc } end
        && start <= input.NowUtc
        && input.NowUtc < end;

    private async Task<CostForecastInput> WithDataAsync(
        Budget budget,
        CostForecastInput input,
        CancellationToken ct
    )
    {
        var today = input.NowUtc.Date;
        var start = input.PeriodStartUtc!.Value.Date;
        var baselineStart = today.AddDays(-CostForecastOptions.BaselineDays);
        var range = new DayRange(start < baselineStart ? start : baselineStart, today);
        var markers = await ReadMarkersAsync(budget, range, ct);
        var rows = await ReadRollupRowsAsync(budget, range, ct);
        var hasSchedule = await HasActiveScheduleAsync(budget, ct);
        var exceeded = rows.Count > runtime.Options.MaxRollupRows;
        return input with
        {
            HasActiveSchedule = hasSchedule,
            SourceLimitExceeded = exceeded,
            Days = exceeded ? [] : BuildDays(markers, rows),
        };
    }

    private Task<List<CostRollupCoverage>> ReadMarkersAsync(
        Budget budget,
        DayRange range,
        CancellationToken ct
    ) =>
        session
            .Db.CostRollupCoverages.AsNoTracking()
            .Where(x =>
                x.TenantId == budget.TenantId
                && x.DayUtc >= range.FromUtc
                && x.DayUtc <= range.ToUtc
            )
            .OrderBy(x => x.DayUtc)
            .Take(CostForecastOptions.BaselineDays + 33)
            .ToListAsync(ct);

    private Task<List<RollupRow>> ReadRollupRowsAsync(
        Budget budget,
        DayRange range,
        CancellationToken ct
    ) =>
        session
            .Db.CostRollups.AsNoTracking()
            .Where(x =>
                x.TenantId == budget.TenantId
                && x.ProjectId == budget.ProjectId
                && x.Granularity == CostRollupGranularities.Day
                && x.BucketStartUtc >= range.FromUtc
                && x.BucketStartUtc <= range.ToUtc
            )
            .OrderBy(x => x.BucketStartUtc)
            .Select(x => new RollupRow(
                x.BucketStartUtc,
                x.TriggerSource,
                x.Runs,
                x.PricedRuns,
                x.CostUsd
            ))
            .Take(runtime.Options.MaxRollupRows + 1)
            .ToListAsync(ct);

    private Task<bool> HasActiveScheduleAsync(Budget budget, CancellationToken ct) =>
        session
            .Db.Schedules.AsNoTracking()
            .AnyAsync(
                s =>
                    s.TenantId == budget.TenantId
                    && s.ProjectId == budget.ProjectId
                    && s.Enabled
                    && s.DeletedUtc == null,
                ct
            );

    // Ngày không có row nhưng có marker là 0 hợp lệ; row không có marker bị bỏ (coverage thiếu).
    private static List<CostForecastDay> BuildDays(
        List<CostRollupCoverage> markers,
        List<RollupRow> rows
    )
    {
        var byDay = rows.ToLookup(r => r.BucketStartUtc);
        return markers.Select(marker => ToDay(marker, byDay[marker.DayUtc].ToList())).ToList();
    }

    private static CostForecastDay ToDay(CostRollupCoverage marker, List<RollupRow> rows) =>
        new()
        {
            DayUtc = marker.DayUtc,
            Coverage = CoverageOf(marker),
            ReadThroughUtc = marker.ReadThroughUtc,
            CompletedUtc = marker.CompletedUtc,
            Runs = rows.Sum(r => r.Runs),
            PricedRuns = rows.Sum(r => r.PricedRuns),
            CostUsd = rows.Sum(r => r.CostUsd),
            ScheduleRuns = RunsOf(rows, RunTriggerSources.Schedule),
            UnknownRuns = RunsOf(rows, RunTriggerSources.Unknown),
        };

    private static int RunsOf(List<RollupRow> rows, string source) =>
        rows.Where(r => r.TriggerSource == source).Sum(r => r.Runs);

    internal static CostForecastCoverageState CoverageOf(CostRollupCoverage marker)
    {
        if (marker.SchemaVersion != CostRollupCoverage.CurrentSchemaVersion)
            return CostForecastCoverageState.Invalid;
        return marker.IsDayClosed
            ? CostForecastCoverageState.Complete
            : CostForecastCoverageState.Partial;
    }
}
