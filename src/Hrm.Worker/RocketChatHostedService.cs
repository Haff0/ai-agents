using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

public sealed class RocketChatHostedService(
    IServiceScopeFactory scopes,
    IOptions<RocketChatOptions> options,
    TimeProvider time,
    ILogger<RocketChatHostedService> logger
) : BackgroundService
{
    public async Task RunOnceAsync(CancellationToken ct)
    {
        if (!options.Value.Enabled)
            return;
        (Guid Id, Guid Tenant)[] rows;
        using (var scan = scopes.CreateScope())
        {
            scan.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
            var db = scan.ServiceProvider.GetRequiredService<AppDbContext>();
            rows = (
                await db.Set<ChatBinding>()
                    .AsNoTracking()
                    .Where(x =>
                        !x.Disconnected
                        && (!x.ReceivePaused || !x.SendPaused)
                        && x.NextPollUtc <= time.GetUtcNow().UtcDateTime
                    )
                    .OrderBy(x => x.NextPollUtc)
                    .Take(100)
                    .Select(x => new { x.Id, x.TenantId })
                    .ToArrayAsync(ct)
            )
                .Select(x => (x.Id, x.TenantId))
                .ToArray();
        }
        foreach (var row in rows)
        {
            using var scope = scopes.CreateScope();
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(row.Tenant, "haff-worker");
            await scope.ServiceProvider.GetRequiredService<ChatOrchestrator>().RunAsync(row.Id, ct);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                logger.LogWarning(
                    "Haff cycle unavailable; inspect integration health. No message/credential bodies logged."
                );
            }
            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(options.Value.PollSeconds),
                    time,
                    stoppingToken
                );
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
