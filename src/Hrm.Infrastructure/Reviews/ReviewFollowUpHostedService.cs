using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Reviews;

/// <summary>Opt-in polling. Each repository scan and each request uses a fresh tenant scope; no anonymous webhook exists.</summary>
public sealed class ReviewFollowUpHostedService(
    IServiceScopeFactory scopes,
    IOptions<FollowUpPolicy> options,
    ILogger<ReviewFollowUpHostedService> logger
) : BackgroundService
{
    private readonly Dictionary<string, int> _offsets = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var policy = options.Value;
        if (!policy.Enabled)
            return;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                foreach (var binding in policy.Repositories)
                    await PollRepositoryAsync(binding, stoppingToken);
                await Task.Delay(TimeSpan.FromSeconds(policy.PollSeconds), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping.
        }
    }

    /// <summary>Quét một repository: lấy một lô request đã xong có PR, rồi xử lý từng request; lỗi chỉ ghi log để vòng sau thử lại.</summary>
    private async Task PollRepositoryAsync(
        ReviewRepositoryBinding binding,
        CancellationToken stoppingToken
    )
    {
        var slug = GitHostPolicy.ParseGitHubRepository(binding.RepositoryUrl).Slug;
        try
        {
            using var scan = scopes.CreateScope();
            scan.ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(binding.TenantId, "review-poll");
            var db = scan.ServiceProvider.GetRequiredService<AppDbContext>();
            var offset = _offsets.GetValueOrDefault(slug);
            var batch = await NextBatchAsync(db, binding, offset, stoppingToken);
            _offsets[slug] = batch.Count < 50 ? 0 : offset + 50;
            foreach (var item in batch)
            {
                if (
                    item.RepoUrl is null
                    || !GitHostPolicy
                        .ParseGitHubRepository(item.RepoUrl)
                        .Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)
                )
                    continue;
                await ProcessRequestAsync(binding, item.Id, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            logger.LogWarning("PR review repository polling could not finish; retrying next poll.");
        }
    }

    private static async Task<List<PollItem>> NextBatchAsync(
        AppDbContext db,
        ReviewRepositoryBinding binding,
        int offset,
        CancellationToken ct
    ) =>
        await db
            .WorkRequests.AsNoTracking()
            .Where(w =>
                w.ProjectId == binding.ProjectId
                && w.Status == WorkRequestStatus.Completed
                && w.PurgedAt == null
                && w.PullRequestNumber != null
                && (
                    (w.PullRequestState != "closed" && w.PullRequestState != "merged")
                    || db.ReviewRounds.Any(r =>
                        r.WorkRequestId == w.Id && r.State != ReviewRoundState.Completed
                    )
                )
            )
            .OrderBy(w => w.CreatedUtc)
            .ThenBy(w => w.Id)
            .Skip(offset)
            .Take(50)
            .Select(w => new PollItem(w.Id, w.RepoUrl))
            .ToListAsync(ct);

    private async Task ProcessRequestAsync(
        ReviewRepositoryBinding binding,
        Guid requestId,
        CancellationToken stoppingToken
    )
    {
        using var work = scopes.CreateScope();
        work.ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(binding.TenantId, "review-follow-up");
        try
        {
            await work
                .ServiceProvider.GetRequiredService<ReviewFixProcessor>()
                .ProcessAsync(requestId, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            logger.LogWarning(
                "PR review follow-up paused for WorkRequest {WorkRequestId}; retrying a durable stage next poll.",
                requestId
            );
        }
    }

    private sealed record PollItem(Guid Id, string? RepoUrl);
}
