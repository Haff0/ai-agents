using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

public sealed class WorkspaceJanitor(
    WorkspaceSweeper sweeper,
    WorkspaceQuota quota,
    IServiceScopeFactory scopes,
    IOptions<WorkspaceOptions> options,
    TimeProvider time,
    ILogger<WorkspaceJanitor> logger
) : BackgroundService
{
    public async Task<WorkspaceSweepResult> SweepOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var activity = scope.ServiceProvider.GetRequiredService<IWorkspaceActivity>();
        var result = await sweeper.SweepAsync(
            activity.IsActiveAsync,
            ct,
            time.GetUtcNow().UtcDateTime,
            TimeSpan.FromMinutes(options.Value.OrphanGraceMinutes)
        );
        var usage = await quota.EnforceAsync(null, admission: false, gc: true, ct);
        if (usage.EvictedRepos > 0 || usage.GarbageCollected > 0)
            logger.LogInformation(
                "Workspace cache evicted {Evicted}, auto-GC checked {Gc}, repos {ReposBytes} bytes, runs {RunsBytes} bytes.",
                usage.EvictedRepos,
                usage.GarbageCollected,
                usage.ReposBytes,
                usage.RunsBytes
            );
        if (result.Removed > 0 || result.Failed > 0)
            logger.LogInformation(
                "Workspace janitor removed {Removed}, failed {Failed}, kept active {Active}.",
                result.Removed,
                result.Failed,
                result.SkippedActive
            );
        return result;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        options.Value.Validate();
        using var timer = new PeriodicTimer(
            TimeSpan.FromMinutes(Math.Max(1, options.Value.CleanupIntervalMinutes)),
            time
        );
        try
        {
            do
            {
                try
                {
                    await SweepOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(
                        "Workspace janitor could not complete this scan; retrying next interval."
                    );
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
