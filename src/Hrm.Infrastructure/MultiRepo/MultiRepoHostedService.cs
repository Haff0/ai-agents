using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.MultiRepo;

public sealed class MultiRepoHostedService(
    IServiceScopeFactory scopes,
    IOptions<MultiRepoPolicy> options,
    ILogger<MultiRepoHostedService> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var policy = options.Value;
        policy.Validate();
        if (!policy.Enabled)
            return;
        // The oldest observation is visited first. Updating each row rotates the bounded scan fairly.
        while (!stoppingToken.IsCancellationRequested)
        {
            foreach (var binding in policy.Repositories)
            {
                try
                {
                    await ScanBindingAsync(binding, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    logger.LogWarning("Linked repository status scan deferred until next poll.");
                }
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(policy.PollSeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task ScanBindingAsync(RepoBinding binding, CancellationToken stoppingToken)
    {
        using var scope = scopes.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(binding.TenantId, "multi-repo-poll");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ids = await db
            .WorkRequestRepos.AsNoTracking()
            .Where(r =>
                r.RepoUrl == binding.RepoUrl
                && r.PullRequestNumber != null
                && r.PullRequestState != "closed"
                && r.PullRequestState != "merged"
                && db.WorkRequests.Any(w =>
                    w.Id == r.WorkRequestId
                    && w.ProjectId == binding.ProjectId
                    && (
                        w.Status == WorkRequestStatus.Completed
                        || w.Status == WorkRequestStatus.Failed
                        || w.Status == WorkRequestStatus.Cancelled
                    )
                )
            )
            .OrderBy(r => r.UpdatedUtc)
            .ThenBy(r => r.Id)
            .Take(50)
            .Select(r => r.WorkRequestId)
            .ToListAsync(stoppingToken);
        foreach (var id in ids.Distinct())
            await RefreshLinkedAsync(binding, id, stoppingToken);
    }

    private async Task RefreshLinkedAsync(
        RepoBinding binding,
        Guid workRequestId,
        CancellationToken stoppingToken
    )
    {
        using var work = scopes.CreateScope();
        work.ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(binding.TenantId, "multi-repo-poll");
        try
        {
            await work
                .ServiceProvider.GetRequiredService<LinkedPullRequestSynchronizer>()
                .RefreshAsync(workRequestId, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                "Linked PR status refresh deferred for {WorkRequestId}.",
                workRequestId
            );
        }
    }
}
