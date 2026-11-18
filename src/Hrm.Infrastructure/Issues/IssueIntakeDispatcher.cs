using Hrm.Application.Abstractions.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Issues;

public sealed class IssueIntakeDispatcher(IServiceScopeFactory scopes, IssueRegistry registry, TimeProvider time,
    ILogger<IssueIntakeDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!registry.Policy.Enabled || !registry.Policy.DispatcherEnabled) return;
        var lastPurge = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(1);
            try
            {
                using var scope = scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
                var processor = scope.ServiceProvider.GetRequiredService<IssueIntakeProcessor>();
                var now = time.GetUtcNow().UtcDateTime;
                if (now - lastPurge > TimeSpan.FromHours(1)) { await processor.PurgeAsync(stoppingToken); lastPurge = now; }
                if (await processor.ProcessOnceAsync(stoppingToken)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // Never log tracker bodies, incoming issue text, credentials or exception chains containing them.
                logger.LogWarning("Issue intake dispatcher could not finish this cycle; retrying in five seconds.");
                delay = TimeSpan.FromSeconds(5);
            }
            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
