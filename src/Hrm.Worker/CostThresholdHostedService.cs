using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker;

/// <summary>Mỗi tenant một page trong shared budget band, không để tenant lớn giữ độc quyền sweep.</summary>
public sealed class CostThresholdHostedService(
    IServiceScopeFactory scopes,
    CostThresholdWorkerRuntime runtime,
    ILogger<CostThresholdHostedService> logger
) : BackgroundService
{
    private readonly SemaphoreSlim _cycle = new(1, 1);
    private readonly CostThresholdSweepCursor _cursor = new();

    public async Task RunOnceAsync(CancellationToken ct)
    {
        if (!runtime.Options.Enabled || !await _cycle.WaitAsync(0, ct))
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
        var errors = runtime.Options.Validate(force: true);
        if (errors.Count != 0)
            throw new InvalidOperationException(string.Join(" ", errors));
        var ids = await ReadTenantPageAsync(runtime.Options.MaxTenantsPerCycle + 1, ct);
        foreach (var id in ids.Take(runtime.Options.MaxTenantsPerCycle))
            await ProcessTenantPageAsync(id, ct);
        if (ids.Count <= runtime.Options.MaxTenantsPerCycle)
            _cursor.FinishSweep();
    }

    private async Task ProcessTenantPageAsync(Guid tenantId, CancellationToken ct)
    {
        CostThresholdBudgetPage? page = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var evaluator = ResolveTenantEvaluator(scope.ServiceProvider, tenantId);
            page = await evaluator.ReadBudgetPageAsync(
                tenantId,
                _cursor.LowerBudgetId,
                runtime.Options.MaxBudgetsPerTenantBatch,
                ct
            );
            foreach (var budgetId in page.BudgetIds)
                await AttemptBudgetAsync(evaluator, tenantId, budgetId, ct);
            _cursor.ObservePage(tenantId, page);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (page is null)
                _cursor.MarkPageFailure(tenantId);
            else
                _cursor.ObservePage(tenantId, page);
            logger.LogWarning(
                "Cost threshold tenant {TenantId} could not finish this page; no complete sweep is recorded.",
                tenantId
            );
        }
    }

    // Composition boundary: set tenant trước khi resolve evaluator/DbContext, mỗi tenant một scope.
    private static ICostThresholdEvaluator ResolveTenantEvaluator(
        IServiceProvider services,
        Guid tenantId
    )
    {
        services.GetRequiredService<ITenantContextAccessor>().SetTenant(tenantId, "cost-threshold");
        return services.GetRequiredService<ICostThresholdEvaluator>();
    }

    private async Task AttemptBudgetAsync(
        ICostThresholdEvaluator evaluator,
        Guid tenantId,
        Guid budgetId,
        CancellationToken ct
    )
    {
        try
        {
            var result = await evaluator.EvaluateBudgetAsync(tenantId, budgetId, ct);
            if (
                result.Status
                is CostThresholdEvaluationStatus.Busy
                    or CostThresholdEvaluationStatus.Failed
            )
                logger.LogWarning(
                    "Cost threshold budget {BudgetId}: {Status} ({Reason}).",
                    budgetId,
                    result.Status,
                    result.Reason
                );
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(
                "Cost threshold budget {BudgetId} failed; later budgets still receive this cycle.",
                budgetId
            );
        }
    }

    private async Task<List<Guid>> ReadTenantPageAsync(int take, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            return await ReadPostgresTenantIdsAsync(db, take, ct);
        if (
            !runtime.AllowInMemoryForTests
            || db.Database.ProviderName != "Microsoft.EntityFrameworkCore.InMemory"
        )
            throw new NotSupportedException(
                "Threshold worker production storage requires PostgreSQL."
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
        if (!runtime.Options.Enabled)
            return;
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(runtime.Options.IntervalSeconds),
            runtime.Clock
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
            logger.LogWarning("Cost threshold cycle unavailable; retrying next interval.");
        }
    }
}

public sealed record CostThresholdWorkerRuntime(
    CostThresholdOptions Options,
    TimeProvider Clock,
    bool AllowInMemoryForTests = false
);
