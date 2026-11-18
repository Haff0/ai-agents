using System.Text.Json;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Infrastructure.Repair;

/// <summary>Short-lived contexts avoid stale parent tracking while each physical CLI is accounted independently.</summary>
public sealed class EfRepairHistory(
    IServiceScopeFactory scopes,
    ITenantContext caller,
    IOutputRedactor redactor
) : IRepairHistory
{
    public async Task<Guid> StartAsync(
        RepairRequest request,
        int index,
        RoutingDecision decision,
        ValidationFailureSummary failure,
        CancellationToken ct
    )
    {
        using var scope = Scope(request);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await Parent(db, request, ct);
        var summary = Redact(failure.Summary);
        var attempt = RepairAttempt.Start(
            request.TenantId,
            request.WorkRequestId,
            request.ParentRunId!.Value,
            index,
            decision.Cli,
            decision.Model,
            decision.Tier.ToString(),
            failure.Signature,
            summary
        );
        db.RepairAttempts.Add(attempt);
        await db.SaveChangesAsync(ct);
        return attempt.Id;
    }

    public async Task<RepairUsage> UsageAsync(
        RepairRequest request,
        Guid? invocationRunId,
        CancellationToken ct
    )
    {
        if (invocationRunId is null)
            return new(null, null, null);
        using var scope = Scope(request);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db
            .AgentRuns.AsNoTracking()
            .SingleAsync(
                r => r.Id == invocationRunId && r.WorkRequestId == request.WorkRequestId,
                ct
            );
        return new(
            run.Id,
            run.InputTokens is { } input && run.OutputTokens is { } output
                ? checked(input + output)
                : null,
            run.CostUsd
        );
    }

    public async Task CompleteAsync(
        RepairRequest request,
        RepairAttemptCompletion completion,
        CancellationToken ct
    )
    {
        using var scope = Scope(request);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var attempt = await db.RepairAttempts.SingleAsync(
            r =>
                r.Id == completion.Id
                && r.ParentRunId == request.ParentRunId
                && r.WorkRequestId == request.WorkRequestId,
            ct
        );
        if (completion.InvocationRunId is { } invocation)
            _ = await db.AgentRuns.SingleAsync(
                r => r.Id == invocation && r.WorkRequestId == request.WorkRequestId,
                ct
            );
        attempt.Complete(
            completion.InvocationRunId,
            completion.Outcome,
            completion.Tokens,
            completion.CostUsd,
            completion.FailureSignature,
            Redact(completion.Summary)
        );
        await db.SaveChangesAsync(ct);
    }

    public async Task SummarizeAsync(
        RepairRequest request,
        RepairSummary summary,
        CancellationToken ct
    )
    {
        using var scope = Scope(request);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await Parent(db, request, ct);
        run.RecordRepairSummary(JsonSerializer.Serialize(summary));
        await db.SaveChangesAsync(ct);
    }

    private IServiceScope Scope(RepairRequest request)
    {
        if (!caller.IsSystem && caller.TenantId != request.TenantId)
            throw new InvalidOperationException("Repair tenant mismatch.");
        var scope = scopes.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(request.TenantId, "repair");
        return scope;
    }

    private static async Task<AgentRun> Parent(
        AppDbContext db,
        RepairRequest request,
        CancellationToken ct
    )
    {
        var run = await db.AgentRuns.SingleAsync(
            r => r.Id == request.ParentRunId && r.WorkRequestId == request.WorkRequestId,
            ct
        );
        var work = await db.WorkRequests.SingleAsync(
            w => w.Id == request.WorkRequestId && w.ProjectId == request.ProjectId,
            ct
        );
        if (run.PurgedAt is not null || work.PurgedAt is not null)
            throw new InvalidOperationException("Cannot repair a purged run.");
        return run;
    }

    private string Redact(string value)
    {
        var safe = redactor.Redact(value);
        return safe.Length <= 16000 ? safe : safe[..16000];
    }
}
