using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Cost;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Cost;

public sealed class BudgetGuardTests
{
    private sealed class Store : IBudgetStore
    {
        public List<(BudgetTarget Target, bool Bypass)> Calls { get; } = new();
        public List<BudgetTarget> Released { get; } = new();
        public List<decimal> Settled { get; } = new();
        public BudgetScope? Block { get; init; }
        public BudgetScope? Throw { get; init; }
        public bool Approved { get; init; }

        public Task<BudgetSnapshot> TryReserveAsync(
            BudgetTarget target,
            decimal estimateUsd,
            DateTime now,
            TimeSpan ttl,
            bool bypass,
            CancellationToken ct
        )
        {
            Calls.Add((target, bypass));
            if (target.Scope == Throw)
                throw new IOException("database unavailable");
            return Task.FromResult(
                new BudgetSnapshot(
                    target.Scope,
                    target.ScopeKey,
                    target.Scope != Block,
                    target.LimitUsd,
                    0,
                    estimateUsd,
                    1,
                    target.LimitRuns,
                    target.Scope == BudgetScope.Request && Approved,
                    "limit"
                )
            );
        }

        public Task ReleaseAsync(
            BudgetTarget target,
            decimal amount,
            DateTime now,
            CancellationToken ct
        )
        {
            Released.Add(target);
            return Task.CompletedTask;
        }

        public Task SettleAsync(
            BudgetTarget target,
            decimal reserved,
            decimal actual,
            DateTime now,
            CancellationToken ct
        )
        {
            lock (Settled)
                Settled.Add(actual);
            return Task.CompletedTask;
        }

        public Task ApproveRequestAsync(
            Guid tenant,
            Guid project,
            Guid request,
            string actor,
            string? reason,
            DateTime now,
            CancellationToken ct
        ) => Task.CompletedTask;

        public Task<IReadOnlyList<BudgetSnapshot>> ListForRequestAsync(
            Guid id,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<BudgetSnapshot>>(Array.Empty<BudgetSnapshot>());
    }

    private static BudgetRunContext Context() =>
        new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "007",
            "claude",
            "unpriced-test-model",
            ModelTier.T2
        );

    private static BudgetGuard Guard(Store store, bool subscription = false)
    {
        var options = new CostOptions
        {
            FallbackEstimateUsd = 1,
            Budgets = new()
            {
                PerRequestUsd = 10,
                PerPlanUsd = 20,
                PerDayUsd = 30,
            },
        };
        var pricing = new PricingOptions();
        if (subscription)
            pricing.Billing["claude"] = CliBilling.Subscription;
        return new BudgetGuard(
            store,
            new CostCalculator(Options.Create(pricing), Options.Create(options)),
            Options.Create(options)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterLimitOrDatabaseFailureReturnsAllEarlierClaims(bool fail)
    {
        var store = new Store
        {
            Block = fail ? null : BudgetScope.Day,
            Throw = fail ? BudgetScope.Day : null,
        };
        var guard = Guard(store);
        if (fail)
            await Assert.ThrowsAsync<IOException>(() => guard.ReserveAsync(Context(), default));
        else
            Assert.False((await guard.ReserveAsync(Context(), default)).Allowed);
        Assert.Equal(
            new[] { BudgetScope.Request, BudgetScope.Plan },
            store.Released.Select(t => t.Scope)
        );
    }

    [Fact]
    public async Task ApprovedRequestBypassesLaterLimitsButStillRecordsClaims()
    {
        var store = new Store { Approved = true };
        var decision = await Guard(store).ReserveAsync(Context(), default);
        Assert.True(decision.Allowed);
        Assert.Equal(3, decision.Reservation!.Claims.Count);
        Assert.False(store.Calls[0].Bypass);
        Assert.All(store.Calls.Skip(1), call => Assert.True(call.Bypass));
    }

    [Fact]
    public async Task ConcurrentSettlementChargesEachClaimOnlyOnce()
    {
        var store = new Store();
        var guard = Guard(store);
        var reservation = (await guard.ReserveAsync(Context(), default)).Reservation!;
        var usage = new RunCostOutcome(100, 10, 0.25m, UsageSources.Cli, null, CostBasis.Priced);
        await Task.WhenAll(
            Enumerable
                .Range(0, 20)
                .Select(_ => Task.Run(() => guard.SettleAsync(reservation, usage, default)))
        );
        Assert.Equal(3, store.Settled.Count);
        Assert.All(store.Settled, actual => Assert.Equal(0.25m, actual));
    }

    [Fact]
    public async Task UnknownCostUsesReservedEstimate_WhileSubscriptionUsesZeroUsd()
    {
        foreach (var subscription in new[] { false, true })
        {
            var store = new Store();
            var guard = Guard(store, subscription);
            var reservation = (await guard.ReserveAsync(Context(), default)).Reservation!;
            await guard.SettleAsync(
                reservation,
                new RunCostOutcome(
                    null,
                    null,
                    null,
                    UsageSources.None,
                    "unknown",
                    CostBasis.NoUsage
                ),
                default
            );
            Assert.All(store.Settled, actual => Assert.Equal(subscription ? 0m : 1m, actual));
        }
    }
}
