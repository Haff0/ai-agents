using System.Text.Json;
using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Infrastructure.Dispatch;

public sealed class EfCandidateHistory(
    IServiceScopeFactory scopes,
    ITenantContext caller,
    IOutputRedactor redactor
) : ICandidateHistory
{
    public async Task<bool> CancellationRequestedAsync(Guid workRequestId, CancellationToken ct)
    {
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var status = await db
            .WorkRequests.Where(w => w.Id == workRequestId)
            .Select(w => (WorkRequestStatus?)w.Status)
            .SingleOrDefaultAsync(ct);
        return status
            is null
                or WorkRequestStatus.Cancelling
                or WorkRequestStatus.Cancelled
                or WorkRequestStatus.Failed;
    }

    public async Task StartAsync(
        PackageExecutionRequest request,
        Guid groupId,
        IReadOnlyList<CandidateExecution> candidates,
        CancellationToken ct
    )
    {
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = await db.WorkRequests.SingleAsync(w => w.Id == request.WorkRequestId, ct);
        if (work.PurgedAt is not null)
            throw new InvalidOperationException("Cannot start candidates for purged work.");
        foreach (var candidate in candidates)
            db.CandidateRuns.Add(
                CandidateRun.Start(
                    candidate.Id,
                    work.TenantId,
                    work.Id,
                    groupId,
                    request.Package.Id,
                    candidate.Index,
                    candidate.Decision.Cli,
                    candidate.Decision.Model
                )
            );
        await db.SaveChangesAsync(ct);
    }

    public async Task<decimal?> CostAsync(
        Guid workRequestId,
        Guid candidateId,
        CancellationToken ct
    )
    {
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var costs = await db
            .AgentRuns.Where(r =>
                r.WorkRequestId == workRequestId && r.CandidateRunId == candidateId
            )
            .Select(r => r.CostUsd)
            .ToListAsync(ct);
        return costs.Any(c => c is null) ? null : costs.Sum(c => c ?? 0m);
    }

    public async Task CompleteAsync(
        Guid workRequestId,
        CandidateResult result,
        CancellationToken ct
    )
    {
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var candidate = await db.CandidateRuns.SingleAsync(
            c => c.Id == result.Id && c.WorkRequestId == workRequestId,
            ct
        );
        var work = await db.WorkRequests.SingleAsync(w => w.Id == workRequestId, ct);
        var reason = redactor.Redact(result.Reason);
        candidate.Complete(
            result.Verdict,
            reason[..Math.Min(reason.Length, 4000)],
            result.Score is null ? null : JsonSerializer.Serialize(result.Score),
            result.CostUsd ?? result.Score?.CostUsd,
            result.Outcome.Cli,
            result.Outcome.Model
        );
        if (work.PurgedAt is not null)
            candidate.PurgeReason();
        await db.SaveChangesAsync(ct);
    }

    private IServiceScope Scope()
    {
        var scope = scopes.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(caller.TenantId ?? DefaultIds.TenantId, "candidates");
        return scope;
    }
}
