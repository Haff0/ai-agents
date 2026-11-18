using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

/// <summary>Rebuild recent days và lịch sử theo cursor quay vòng, không chỉ phục vụ những tenant đầu.</summary>
public sealed class CostRollupHostedService(
    IServiceScopeFactory scopes,
    IOptions<CostRollupOptions> options,
    TimeProvider time,
    ILogger<CostRollupHostedService> logger
) : BackgroundService
{
    private readonly SemaphoreSlim _cycle = new(1, 1);
    private int _tenantOffset;
    private DateTime? _historyDay;

    public async Task RunOnceAsync(CancellationToken ct)
    {
        if (!options.Value.Enabled || !await _cycle.WaitAsync(0, ct))
            return;
        try
        {
            var o = options.Value;
            var today = time.GetUtcNow().UtcDateTime.Date;
            var cutoff = today.AddDays(-o.RollupRetentionDays);
            if (_historyDay is null || _historyDay < cutoff || _historyDay >= today.AddDays(-1))
                _historyDay = cutoff;

            var (tenants, wrapped) = await NextTenantsAsync(today, cutoff, ct);
            var days = DaysToRebuild(today, cutoff, o.HistoryDaysPerTenant);
            foreach (var id in tenants)
                await RebuildTenantAsync(id, days, ct);
            if (wrapped)
                AdvanceHistory(today, cutoff, o.HistoryDaysPerTenant);
        }
        finally
        {
            _cycle.Release();
        }
    }

    /// <summary>Trang tenant kế tiếp theo con trỏ quay vòng; hết danh sách thì quay về đầu và tiến cửa sổ lịch sử.</summary>
    private async Task<(List<Guid> Tenants, bool Wrapped)> NextTenantsAsync(
        DateTime today,
        DateTime cutoff,
        CancellationToken ct
    )
    {
        var o = options.Value;
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Task<List<Guid>> Page() =>
            db
                .Tenants.AsNoTracking()
                .OrderBy(x => x.Id)
                .Skip(_tenantOffset)
                .Take(o.MaxTenantsPerCycle)
                .Select(x => x.Id)
                .ToListAsync(ct);
        var tenants = await Page();
        if (tenants.Count == 0 && _tenantOffset != 0)
        {
            _tenantOffset = 0;
            AdvanceHistory(today, cutoff, o.HistoryDaysPerTenant);
            tenants = await Page();
        }
        var wrapped = tenants.Count < o.MaxTenantsPerCycle;
        _tenantOffset =
            wrapped || _tenantOffset > int.MaxValue - tenants.Count
                ? 0
                : _tenantOffset + tenants.Count;
        return (tenants, wrapped);
    }

    /// <summary>Hôm nay, hôm qua và một đoạn lịch sử theo cửa sổ hiện tại.</summary>
    private HashSet<DateTime> DaysToRebuild(DateTime today, DateTime cutoff, int historyDays)
    {
        var days = new HashSet<DateTime> { today, today.AddDays(-1) };
        for (var i = 0; i < historyDays; i++)
        {
            var historical = _historyDay!.Value.AddDays(i);
            if (historical >= cutoff && historical < today.AddDays(-1))
                days.Add(historical);
        }
        return days;
    }

    private async Task RebuildTenantAsync(Guid id, HashSet<DateTime> days, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(id, "cost-rollup");
            var builder = scope.ServiceProvider.GetRequiredService<ICostRollupBuilder>();
            foreach (var day in days.OrderByDescending(x => x))
            {
                var result = await builder.RebuildDayAsync(id, day, ct);
                if (result.Status != CostRollupDayStatus.Completed)
                    logger.LogWarning(
                        "Cost rollup tenant {TenantId}, day {DayUtc}: {Status} ({Code}).",
                        id,
                        day,
                        result.Status,
                        result.ErrorCode
                    );
            }
            await builder.CleanupAsync(id, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                "Cost rollup tenant {TenantId} could not finish this cycle; no all-success result is recorded.",
                id
            );
        }
    }

    private void AdvanceHistory(DateTime today, DateTime cutoff, int days)
    {
        var next = (_historyDay ?? cutoff).AddDays(days);
        _historyDay = next >= today.AddDays(-1) ? cutoff : next;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
            return;
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(options.Value.IntervalSeconds),
            time
        );
        try
        {
            do
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning("Cost rollup cycle unavailable; retrying next interval.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
