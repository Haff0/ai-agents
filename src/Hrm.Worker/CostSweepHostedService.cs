using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker;

/// <summary>Cấu hình chung của job quét: mỗi chu kỳ một page mỗi tenant trong shared band.</summary>
public sealed record CostSweepSettings(
    string Name,
    bool Enabled,
    int IntervalSeconds,
    int MaxTenantsPerCycle,
    int PageSize,
    Func<IReadOnlyList<string>> ValidateForced,
    TimeProvider Clock,
    bool AllowInMemoryForTests
);

/// <summary>
/// Khung quét dùng chung cho job dự báo và bất thường: shared band cursor, nonoverlap, huỷ không bị coi là xong page,
/// lỗi một mục không chặn mục sau. Lớp con chỉ cung cấp cách đọc page và xử lý một mục.
/// </summary>
public abstract class CostSweepHostedService<TService>(
    IServiceScopeFactory scopes,
    CostSweepSettings settings,
    ILogger logger
) : BackgroundService
    where TService : notnull
{
    private readonly SemaphoreSlim _cycle = new(1, 1);
    private readonly CostThresholdSweepCursor _cursor = new();

    protected abstract Task<CostThresholdBudgetPage> ReadPageAsync(
        TService service,
        Guid tenantId,
        CostSweepPageRequest page,
        CancellationToken ct
    );

    protected abstract Task AttemptItemAsync(
        TService service,
        Guid tenantId,
        Guid itemId,
        CancellationToken ct
    );

    protected abstract string TenantSubject { get; }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        if (!settings.Enabled || !await _cycle.WaitAsync(0, ct))
            return;
        try
        {
            await RunCycleAsync(ct);
        }
        finally
        {
            _cycle.Release();
        }
    }

    private async Task RunCycleAsync(CancellationToken ct)
    {
        var errors = settings.ValidateForced();
        if (errors.Count != 0)
            throw new InvalidOperationException(string.Join(" ", errors));
        var ids = await ReadTenantPageAsync(settings.MaxTenantsPerCycle + 1, ct);
        foreach (var id in ids.Take(settings.MaxTenantsPerCycle))
            await ProcessTenantPageAsync(id, ct);
        if (ids.Count <= settings.MaxTenantsPerCycle)
            _cursor.FinishSweep();
    }

    private async Task ProcessTenantPageAsync(Guid tenantId, CancellationToken ct)
    {
        CostThresholdBudgetPage? page = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var service = ResolveTenantService(scope.ServiceProvider, tenantId);
            page = await ReadPageAsync(
                service,
                tenantId,
                new(_cursor.LowerBudgetId, settings.PageSize),
                ct
            );
            foreach (var itemId in page.BudgetIds)
                await AttemptSafelyAsync(service, tenantId, itemId, ct);
            _cursor.ObservePage(tenantId, page);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (page is null)
                _cursor.MarkPageFailure(tenantId);
            else
                _cursor.ObservePage(tenantId, page);
            logger.LogWarning(
                "Cost {Job} tenant {TenantId} could not finish this page; no complete sweep is recorded.",
                settings.Name,
                tenantId
            );
        }
    }

    // Composition boundary: set tenant trước khi resolve service/DbContext, mỗi tenant một scope.
    private TService ResolveTenantService(IServiceProvider services, Guid tenantId)
    {
        services.GetRequiredService<ITenantContextAccessor>().SetTenant(tenantId, TenantSubject);
        return services.GetRequiredService<TService>();
    }

    private async Task AttemptSafelyAsync(
        TService service,
        Guid tenantId,
        Guid itemId,
        CancellationToken ct
    )
    {
        try
        {
            await AttemptItemAsync(service, tenantId, itemId, ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(
                "Cost {Job} item {ItemId} failed; later items still receive this cycle.",
                settings.Name,
                itemId
            );
        }
    }

    protected void LogUnit(Guid itemId, object status, string? reason) =>
        logger.LogWarning(
            "Cost {Job} item {ItemId}: {Status} ({Reason}).",
            settings.Name,
            itemId,
            status,
            reason
        );

    private async Task<List<Guid>> ReadTenantPageAsync(int take, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            return await ReadPostgresTenantIdsAsync(db, take, ct);
        if (
            !settings.AllowInMemoryForTests
            || db.Database.ProviderName != "Microsoft.EntityFrameworkCore.InMemory"
        )
            throw new NotSupportedException(
                $"Cost {settings.Name} worker production storage requires PostgreSQL."
            );
        return await ReadTestTenantIdsAsync(db, take, ct);
    }

    private Task<List<Guid>> ReadPostgresTenantIdsAsync(
        AppDbContext db,
        int take,
        CancellationToken ct
    ) =>
        _cursor.TenantAfter is { } after
            ? db
                .Database.SqlQuery<Guid>(
                    $"SELECT \"Id\" AS \"Value\" FROM \"Tenants\" WHERE \"Id\" > {after} ORDER BY \"Id\" LIMIT {take}"
                )
                .ToListAsync(ct)
            : db
                .Database.SqlQuery<Guid>(
                    $"SELECT \"Id\" AS \"Value\" FROM \"Tenants\" ORDER BY \"Id\" LIMIT {take}"
                )
                .ToListAsync(ct);

    private async Task<List<Guid>> ReadTestTenantIdsAsync(
        AppDbContext db,
        int take,
        CancellationToken ct
    )
    {
        var ids = await db.Tenants.AsNoTracking().Select(t => t.Id).ToListAsync(ct);
        return ids.Where(id =>
                _cursor.TenantAfter is null
                || CostThresholdGuidOrder.Compare(id, _cursor.TenantAfter.Value) > 0
            )
            .OrderBy(id => id.ToString("N"), StringComparer.Ordinal)
            .Take(take)
            .ToList();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled)
            return;
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(settings.IntervalSeconds),
            settings.Clock
        );
        try
        {
            do
            {
                await AttemptCycleAsync(stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task AttemptCycleAsync(CancellationToken ct)
    {
        try
        {
            await RunOnceAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(
                "Cost {Job} cycle unavailable; retrying next interval.",
                settings.Name
            );
        }
    }
}

public readonly record struct CostSweepPageRequest(Guid? After, int Size);
