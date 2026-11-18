using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Plans;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

/// <summary>
/// Nhận các PlanRun đã duyệt (hoặc đang chạy mà lease đã hết hạn, vd. Worker trước chết) và giao cho
/// <see cref="PlanRunExecutor"/> (plan 055). Quét DB định kỳ: bền vững qua khởi động lại, không cần hàng đợi riêng.
/// </summary>
public sealed class PlanRunHostedService(
    IServiceScopeFactory scopes,
    PlanRunExecutor executor,
    IOptions<PlanRunWorkerOptions> options,
    TimeProvider time,
    ILogger<PlanRunHostedService> logger
) : BackgroundService
{
    private readonly string _owner = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
            return;
        var running = new List<Task>();
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(Math.Clamp(options.Value.PollSeconds, 1, 300))
        );
        try
        {
            do
            {
                running.RemoveAll(t => t.IsCompleted);
                try
                {
                    var free = Math.Clamp(options.Value.MaxConcurrentRuns, 1, 8) - running.Count;
                    if (free > 0)
                        foreach (var (tenant, id) in await DueAsync(free, stoppingToken))
                            running.Add(RunAsync(tenant, id, stoppingToken));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "PlanRun scan failed; retrying on the next cycle.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }

        await Task.WhenAll(running);
    }

    private async Task RunAsync(Guid tenant, Guid id, CancellationToken ct)
    {
        try
        {
            await executor.ExecuteAsync(
                tenant,
                id,
                _owner,
                sp => sp.GetRequiredService<IPlanRunEngine>(),
                ct
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "PlanRun {Run} execution failed", id);
        }
    }

    private async Task<List<(Guid Tenant, Guid Id)>> DueAsync(int take, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        var retryAfter = now.AddSeconds(-30); // giãn cách thử lại bước mở PR
        var due = await db
            .PlanRuns.AsNoTracking()
            .Where(r =>
                (
                    r.State == PlanRunState.Approved
                    || r.State == PlanRunState.Running
                    || r.State == PlanRunState.Integrating
                )
                && (r.LeaseExpiresUtc == null || r.LeaseExpiresUtc < now)
                && (r.State != PlanRunState.Integrating || r.UpdatedUtc < retryAfter)
            )
            .OrderBy(r => r.UpdatedUtc)
            .Take(take)
            .Select(r => new { r.TenantId, r.Id })
            .ToListAsync(ct);
        return due.Select(r => (r.TenantId, r.Id)).ToList();
    }
}
