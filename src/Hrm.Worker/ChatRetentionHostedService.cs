using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Worker;

/// <summary>Content retention continues for paused/disconnected bindings and when chat polling is disabled.</summary>
public sealed class ChatRetentionHostedService(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<ChatRetentionHostedService> logger
) : BackgroundService
{
    public async Task RunOnceAsync(CancellationToken ct)
    {
        (Guid Id, Guid Tenant)[] rows;
        using (var scan = scopes.CreateScope())
        {
            scan.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
            var db = scan.ServiceProvider.GetRequiredService<AppDbContext>();
            // A disabled integration must also work before the optional schema upgrade has been applied.
            if (
                db.Database.IsNpgsql()
                && !await db
                    .Database.SqlQueryRaw<bool>(
                        """
                        SELECT to_regclass('"ChatBindings"') IS NOT NULL AS "Value"
                        """
                    )
                    .SingleAsync(ct)
            )
                return;
            rows = (
                await db.Set<ChatBinding>()
                    .AsNoTracking()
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
                .SetTenant(row.Tenant, "haff-retention");
            await scope
                .ServiceProvider.GetRequiredService<ChatOrchestrator>()
                .MaintainAsync(row.Id, ct);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
                    "Haff retention deferred; check database availability. No content logged."
                );
            }
            try
            {
                await Task.Delay(TimeSpan.FromHours(1), time, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
