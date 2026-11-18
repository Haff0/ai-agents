using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Infrastructure.Cost;

/// <summary>Không đặt chỗ được ngân sách vì tranh chấp kéo dài; run dừng thay vì chạy không kiểm soát.</summary>
public sealed class BudgetContentionException : Exception
{
    public BudgetContentionException(string message, Exception? inner = null)
        : base(message, inner) { }
}

/// <summary>
/// Lưu bộ đếm ngân sách trong Postgres. Mỗi thao tác dùng một <see cref="AppDbContext"/> riêng (không đụng tới context của
/// request đang chạy) và dùng token đồng thời <c>Budget.Version</c>: hai Worker cùng đặt chỗ thì một bên bị
/// <see cref="DbUpdateConcurrencyException"/>, đọc lại số mới nhất rồi quyết định lại — nên tổng đặt chỗ không bao giờ vượt trần
/// vì "kiểm tra rồi mới ghi" lệch nhau. Id bộ đếm suy ra từ khoá phạm vi nên hai bên cùng tạo lần đầu cũng va nhau ở khoá chính.
/// </summary>
public sealed class EfBudgetStore : IBudgetStore
{
    private const int MaxAttempts = 12;

    private readonly DbContextOptions<AppDbContext> _options;
    private readonly ITenantContext _tenant;

    public EfBudgetStore(DbContextOptions<AppDbContext> options, ITenantContext tenant)
    {
        _options = options;
        _tenant = tenant;
    }

    public async Task<BudgetSnapshot> TryReserveAsync(
        BudgetTarget target,
        decimal estimateUsd,
        DateTime nowUtc,
        TimeSpan ttl,
        bool bypassLimits,
        CancellationToken ct
    )
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            await using var db = NewContext();
            var budget = await FindAsync(
                db,
                target.TenantId,
                target.ProjectId,
                target.Scope,
                target.ScopeKey,
                ct
            );
            var created = false;
            if (budget is null)
            {
                var seed = await SeedSpentAsync(db, target, ct);
                budget = Budget.Create(
                    target.TenantId,
                    target.ProjectId,
                    target.Scope,
                    target.ScopeKey,
                    nowUtc,
                    target.PeriodStartUtc,
                    target.PeriodEndUtc,
                    DeterministicId(
                        target.TenantId,
                        target.ProjectId,
                        target.Scope,
                        target.ScopeKey
                    ),
                    initialSpentUsd: seed,
                    initialRuns: await SeedRunsAsync(db, target, ct)
                );
                db.Budgets.Add(budget);
                created = true;
            }

            var result = budget.TryReserve(
                estimateUsd,
                target.LimitUsd,
                target.LimitRuns,
                nowUtc,
                ttl,
                bypassLimits
            );
            if (!result.Reserved)
                return ToSnapshot(budget, result);

            try
            {
                await db.SaveChangesAsync(ct);
                return ToSnapshot(budget, result);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Bên khác vừa đổi bộ đếm: đọc lại số mới nhất rồi quyết định lại.
            }
            catch (DbUpdateException ex)
                when (created && ex.InnerException is PostgresException { SqlState: "23505" })
            {
                // Bên khác vừa tạo bộ đếm này (va khoá chính): lần sau sẽ thấy nó.
            }

            await BackoffAsync(attempt, ct);
        }

        throw new BudgetContentionException(
            $"Could not reserve {target.Scope} budget {target.ScopeKey} after {MaxAttempts} attempts (heavy contention)."
        );
    }

    public Task SettleAsync(
        BudgetTarget target,
        decimal reservedUsd,
        decimal actualUsd,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        MutateAsync(
            target.TenantId,
            target.ProjectId,
            target.Scope,
            target.ScopeKey,
            b => b.Settle(reservedUsd, actualUsd, nowUtc),
            ct
        );

    public Task ReleaseAsync(
        BudgetTarget target,
        decimal reservedUsd,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        MutateAsync(
            target.TenantId,
            target.ProjectId,
            target.Scope,
            target.ScopeKey,
            b => b.Release(reservedUsd, nowUtc),
            ct
        );

    public async Task ApproveRequestAsync(
        Guid tenantId,
        Guid projectId,
        Guid workRequestId,
        string approvedBy,
        string? reason,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var key = workRequestId.ToString("N");
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            await using var db = NewContext();
            var budget = await FindAsync(db, tenantId, projectId, BudgetScope.Request, key, ct);
            var created = false;
            if (budget is null)
            {
                var seed = await SeedSpentAsync(
                    db,
                    new BudgetTarget(tenantId, projectId, BudgetScope.Request, key, null, null),
                    ct
                );
                budget = Budget.Create(
                    tenantId,
                    projectId,
                    BudgetScope.Request,
                    key,
                    nowUtc,
                    id: DeterministicId(tenantId, projectId, BudgetScope.Request, key),
                    initialSpentUsd: seed,
                    initialRuns: await SeedRunsAsync(
                        db,
                        new BudgetTarget(tenantId, projectId, BudgetScope.Request, key, null, null),
                        ct
                    )
                );
                db.Budgets.Add(budget);
                created = true;
            }

            budget.Approve(approvedBy, reason, nowUtc);
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateConcurrencyException) { }
            catch (DbUpdateException ex)
                when (created && ex.InnerException is PostgresException { SqlState: "23505" })
            {
                // Another writer created the counter; retry with its persisted version.
            }

            await BackoffAsync(attempt, ct);
        }

        throw new BudgetContentionException(
            $"Could not record the budget approval for request {workRequestId}."
        );
    }

    public async Task<IReadOnlyList<BudgetSnapshot>> ListForRequestAsync(
        Guid workRequestId,
        CancellationToken ct
    )
    {
        await using var db = NewContext();
        var key = workRequestId.ToString("N");
        var rows = await db
            .Budgets.AsNoTracking()
            .Where(x => x.Scope == BudgetScope.Request && x.ScopeKey == key)
            .ToListAsync(ct);
        return rows.Select(b => new BudgetSnapshot(
                b.Scope,
                b.ScopeKey,
                true,
                b.LimitUsd,
                b.SpentUsd,
                b.ReservedUsd,
                b.Runs,
                b.LimitRuns,
                b.IsApproved,
                null
            ))
            .ToList();
    }

    private async Task MutateAsync(
        Guid tenantId,
        Guid projectId,
        BudgetScope scope,
        string key,
        Action<Budget> change,
        CancellationToken ct
    )
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            await using var db = NewContext();
            var budget = await FindAsync(db, tenantId, projectId, scope, key, ct);
            if (budget is null)
                return; // chưa từng đặt chỗ ở đây: không có gì để chốt

            change(budget);
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateConcurrencyException) { }

            await BackoffAsync(attempt, ct);
        }

        throw new BudgetContentionException(
            $"Could not update {scope} budget {key} after {MaxAttempts} attempts."
        );
    }

    private AppDbContext NewContext() => new(_options, _tenant);

    private static Task<Budget?> FindAsync(
        AppDbContext db,
        Guid tenantId,
        Guid projectId,
        BudgetScope scope,
        string key,
        CancellationToken ct
    ) =>
        db.Budgets.FirstOrDefaultAsync(
            x =>
                x.TenantId == tenantId
                && x.ProjectId == projectId
                && x.Scope == scope
                && x.ScopeKey == key,
            ct
        );

    /// <summary>Tổng chi phí AgentRun đã có trong phạm vi/kỳ này: bộ đếm mới bắt đầu từ sự thật, không từ 0.</summary>
    private static async Task<decimal> SeedSpentAsync(
        AppDbContext db,
        BudgetTarget t,
        CancellationToken ct
    )
    {
        switch (t.Scope)
        {
            case BudgetScope.Request
            or BudgetScope.ScheduledRequest
                when Guid.TryParseExact(t.ScopeKey, "N", out var requestId):
                return await db
                    .AgentRuns.AsNoTracking()
                    .Where(r => r.WorkRequestId == requestId && r.CostUsd != null)
                    .SumAsync(r => r.CostUsd!.Value, ct);

            case BudgetScope.ReviewRound when Guid.TryParseExact(t.ScopeKey, "N", out var roundId):
                return await db
                    .AgentRuns.AsNoTracking()
                    .Where(r => r.ReviewRoundId == roundId && r.CostUsd != null)
                    .SumAsync(r => r.CostUsd!.Value, ct);
            case BudgetScope.ScheduleMonth
                when t.PeriodStartUtc is { } allocationMonth
                    && t.ScopeKey.Length >= 32
                    && Guid.TryParseExact(t.ScopeKey[..32], "N", out var scheduleId):
                return await (
                    from r in db.AgentRuns.AsNoTracking()
                    join w in db.WorkRequests.AsNoTracking() on r.WorkRequestId equals w.Id
                    where
                        w.ProjectId == t.ProjectId
                        && w.ScheduleId == scheduleId
                        && w.ScheduleBudgetMonthUtc == allocationMonth
                        && r.CostUsd != null
                    select r.CostUsd!.Value
                ).SumAsync(ct);
            case BudgetScope.Plan:
                return await (
                    from r in db.AgentRuns.AsNoTracking()
                    join w in db.WorkRequests.AsNoTracking() on r.WorkRequestId equals w.Id
                    where w.ProjectId == t.ProjectId && r.PlanId == t.ScopeKey && r.CostUsd != null
                    select r.CostUsd!.Value
                ).SumAsync(ct);

            case BudgetScope.Day
            or BudgetScope.Month
                when t.PeriodStartUtc is { } periodStart && t.PeriodEndUtc is { } periodEnd:
                return await (
                    from r in db.AgentRuns.AsNoTracking()
                    join w in db.WorkRequests.AsNoTracking() on r.WorkRequestId equals w.Id
                    where
                        w.ProjectId == t.ProjectId
                        && r.StartedUtc >= periodStart
                        && r.StartedUtc < periodEnd
                        && r.CostUsd != null
                    select r.CostUsd!.Value
                ).SumAsync(ct);

            default:
                return 0m;
        }
    }

    private static async Task<int> SeedRunsAsync(
        AppDbContext db,
        BudgetTarget t,
        CancellationToken ct
    )
    {
        var query =
            from r in db.AgentRuns.AsNoTracking()
            join w in db.WorkRequests.AsNoTracking() on r.WorkRequestId equals w.Id
            where w.ProjectId == t.ProjectId
            select r;
        return t.Scope switch
        {
            BudgetScope.Request
            or BudgetScope.ScheduledRequest
                when Guid.TryParseExact(t.ScopeKey, "N", out var requestId) =>
                await query.CountAsync(r => r.WorkRequestId == requestId, ct),
            BudgetScope.ReviewRound when Guid.TryParseExact(t.ScopeKey, "N", out var roundId) =>
                await query.CountAsync(r => r.ReviewRoundId == roundId, ct),
            BudgetScope.Plan => await query.CountAsync(r => r.PlanId == t.ScopeKey, ct),
            BudgetScope.Day
            or BudgetScope.Month when t.PeriodStartUtc is { } start && t.PeriodEndUtc is { } end =>
                await query.CountAsync(r => r.StartedUtc >= start && r.StartedUtc < end, ct),
            _ => 0,
        };
    }

    private static BudgetSnapshot ToSnapshot(Budget b, BudgetReserveResult r) =>
        new(
            b.Scope,
            b.ScopeKey,
            r.Reserved,
            r.LimitUsd,
            r.SpentUsd,
            r.ReservedUsd,
            r.Runs,
            r.LimitRuns,
            r.Approved,
            r.BlockedReason
        );

    private static Guid DeterministicId(
        Guid tenantId,
        Guid projectId,
        BudgetScope scope,
        string key
    )
    {
        var bytes = SHA256.HashData(
            Encoding.UTF8.GetBytes($"budget|{tenantId:N}|{projectId:N}|{(int)scope}|{key}")
        );
        return new Guid(bytes.AsSpan(0, 16));
    }

    private static Task BackoffAsync(int attempt, CancellationToken ct) =>
        Task.Delay(Random.Shared.Next(2, 10 + attempt * 6), ct);
}
