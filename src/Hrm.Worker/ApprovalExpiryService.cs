using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker;

/// <summary>Expires pending decisions even when the original Worker that created them has restarted.</summary>
public sealed class ApprovalExpiryService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ApprovalExpiryService> _logger;

    public ApprovalExpiryService(IServiceScopeFactory scopes, ILogger<ApprovalExpiryService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
                    var expired = await scope
                        .ServiceProvider.GetRequiredService<IApprovalService>()
                        .ExpireDueAsync(stoppingToken);
                    if (expired > 0)
                        _logger.LogInformation("Expired {Count} human approvals.", expired);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Approval expiry failed; retrying on next cycle.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }
}
