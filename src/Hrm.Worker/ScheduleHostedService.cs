using Hrm.Application.Abstractions.Schedules;
using Hrm.Application.Abstractions.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker;

public sealed class ScheduleHostedService(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<ScheduleHostedService> logger
) : BackgroundService
{
    public async Task RunOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> ids;
        using (var scope = scopes.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
            ids = await scope
                .ServiceProvider.GetRequiredService<IScheduleStore>()
                .DueAsync(time.GetUtcNow().UtcDateTime, 100, ct);
        }
        foreach (var id in ids)
        {
            try
            {
                using var scope = scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
                await scope
                    .ServiceProvider.GetRequiredService<IScheduleStore>()
                    .FireAsync(id, null, Guid.NewGuid().ToString("N"), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(
                    "Schedule {ScheduleId} could not finish this cycle; retrying next poll.",
                    id
                );
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), time);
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
                    logger.LogWarning("Schedule scan unavailable; retrying next poll.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
