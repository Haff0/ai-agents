using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

/// <summary>Prepay implementer and reviewer for every member, all-or-none before any member starts.</summary>
public sealed class CandidateGroupBudget(
    IServiceScopeFactory scopes,
    ITenantContext caller,
    IOptions<CostOptions> options,
    IOptions<CandidatePolicy> candidatesPolicy,
    IOptions<DispatchOptions> dispatch,
    IModelRouter router
) : ICandidateGroupBudget
{
    internal static readonly AsyncLocal<Bucket?> Current = new();

    internal sealed record PrepaidRun(RoutingDecision Decision, BudgetReservation Reservation);

    internal sealed class Bucket(Guid id, Guid requestId)
    {
        public Guid Id { get; } = id;
        public Guid RequestId { get; } = requestId;
        public List<PrepaidRun> Reservations { get; } = new();

        public BudgetReservation? Take(string cli, string model, ModelTier tier)
        {
            lock (Reservations)
            {
                var index = Reservations.FindIndex(r =>
                    r.Decision.Cli == cli && r.Decision.Model == model && r.Decision.Tier == tier
                );
                if (index < 0)
                    return null;
                var reservation = Reservations[index].Reservation;
                Reservations.RemoveAt(index);
                return reservation;
            }
        }
    }

    /// <summary>Dịch vụ ngân sách, request gói và project dùng chung cho mọi lần đặt chỗ của nhóm candidate.</summary>
    private sealed record ReserveContext(
        IBudgetGuard Guard,
        PackageExecutionRequest Request,
        Guid Project
    );

    public async Task<ICandidateBudgetLease> ReserveAsync(
        PackageExecutionRequest request,
        IReadOnlyList<CandidateExecution> candidates,
        CancellationToken ct
    )
    {
        if (!options.Value.Enabled)
            throw new InvalidOperationException("Best-of-N requires enabled cost accounting.");
        var scope = scopes.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(caller.TenantId ?? DefaultIds.TenantId, "candidates");
        var guard = scope.ServiceProvider.GetRequiredService<IBudgetGuard>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await DispatchCostRunner.EnsureAnchorAsync(
            db,
            new(
                request.WorkRequestId,
                request.Package.PlanId,
                request.Package.Id,
                candidates[0].Decision.Tier
            ),
            caller.TenantId ?? DefaultIds.TenantId,
            DefaultIds.ProjectIdFor(caller.TenantId ?? DefaultIds.TenantId),
            ct
        );
        var project = await db
            .WorkRequests.Where(w => w.Id == request.WorkRequestId)
            .Select(w => w.ProjectId)
            .SingleAsync(ct);
        var lease = new Lease(
            scope,
            guard,
            candidates.Select(c => new Bucket(c.Id, request.WorkRequestId)).ToArray()
        );
        try
        {
            var context = new ReserveContext(guard, request, project);
            foreach (var candidate in candidates)
                await ReserveCandidateAsync(context, lease, candidate, ct);
            return lease;
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    /// <summary>Đặt chỗ cho cả bước implement và bước review của một candidate (review có thể được nâng tier).</summary>
    private async Task ReserveCandidateAsync(
        ReserveContext context,
        Lease lease,
        CandidateExecution candidate,
        CancellationToken ct
    )
    {
        var review =
            dispatch.Value.ReviewerTierBump > 0
                ? router.Escalate(candidate.Decision) ?? candidate.Decision
                : candidate.Decision;
        foreach (var decision in new[] { candidate.Decision, review })
        {
            var reservation = await ReserveDecisionAsync(context, decision, ct);
            lease
                .Buckets.Single(b => b.Id == candidate.Id)
                .Reservations.Add(new(decision, reservation));
        }
    }

    private async Task<BudgetReservation> ReserveDecisionAsync(
        ReserveContext context,
        RoutingDecision decision,
        CancellationToken ct
    )
    {
        var request = context.Request;
        var reservation = await context.Guard.ReserveAsync(
            new(
                caller.TenantId ?? DefaultIds.TenantId,
                context.Project,
                request.WorkRequestId,
                request.Package.PlanId,
                decision.Cli,
                decision.Model,
                decision.Tier,
                candidatesPolicy.Value.GroupTimeoutMinutes + 5
            ),
            ct
        );
        if (!reservation.Allowed)
            throw new BudgetExceededException(reservation.Block!);
        return reservation.Reservation
            ?? throw new InvalidOperationException("Candidate admission requires a reservation.");
    }

    private sealed class Lease(IServiceScope scope, IBudgetGuard guard, Bucket[] buckets)
        : ICandidateBudgetLease
    {
        public Bucket[] Buckets { get; } = buckets;

        public IDisposable Enter(Guid id)
        {
            var old = Current.Value;
            Current.Value = Buckets.Single(b => b.Id == id);
            return new Restore(old);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                foreach (var bucket in Buckets)
                {
                    foreach (var item in bucket.Reservations)
                        await guard.SettleAsync(item.Reservation, null, CancellationToken.None);
                }
            }
            finally
            {
                scope.Dispose();
            }
        }
    }

    private sealed class Restore(Bucket? old) : IDisposable
    {
        public void Dispose() => Current.Value = old;
    }
}
