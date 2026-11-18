using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Reviews;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Reviews;

[Collection("WorkspaceLifecycle")]
public sealed class ReviewStoreBudgetTests
{
    [Fact]
    public async Task Duplicate_parallel_admission_and_claim_have_one_round_receipt_and_owner()
    {
        using var rig = new ReviewTestRig(false);
        var admitted = await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(async _ =>
                {
                    using var scope = rig.Scope();
                    var store = scope.ServiceProvider.GetRequiredService<ReviewRoundStore>();
                    var work = (await store.ParentAsync(rig.RequestId, default))!;
                    var feedback = (
                        await scope
                            .ServiceProvider.GetRequiredService<IReviewFeedbackCollector>()
                            .CollectAsync(work, default)
                    )!;
                    return (
                        await store.AdmitAsync(work, feedback, ReviewPolicyTests.Policy(), default)
                    )!.Id;
                })
        );
        Assert.Single(admitted.Distinct());
        var claims = await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(async _ =>
                {
                    using var scope = rig.Scope();
                    return await scope
                        .ServiceProvider.GetRequiredService<ReviewRoundStore>()
                        .ClaimAsync(rig.RequestId, Guid.NewGuid().ToString("N"), default);
                })
        );
        Assert.Single(claims.Where(r => r is not null));
        using var check = rig.Scope();
        var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.ReviewRounds.CountAsync());
        Assert.Equal(1, await db.ReviewReceipts.CountAsync());
    }

    [Fact]
    public async Task Request_budget_approval_never_bypasses_round_cap_and_unknown_usage_consumes_estimate()
    {
        using var rig = new ReviewTestRig(false);
        using var scope = rig.Scope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<ReviewRoundStore>();
        var work = (await store.ParentAsync(rig.RequestId, default))!;
        var round = (
            await store.AdmitAsync(
                work,
                (
                    await services
                        .GetRequiredService<IReviewFeedbackCollector>()
                        .CollectAsync(work, default)
                )!,
                ReviewPolicyTests.Policy(),
                default
            )
        )!;
        await store.ClaimAsync(work.Id, "budget-test", default);
        var budgetStore = new EfBudgetStore(
            services.GetRequiredService<DbContextOptions<AppDbContext>>(),
            services.GetRequiredService<ITenantContext>()
        );
        await budgetStore.ApproveRequestAsync(
            work.TenantId,
            work.ProjectId,
            work.Id,
            "maintainer",
            "old request approval",
            DateTime.UtcNow,
            default
        );
        var options = new CostOptions
        {
            FallbackEstimateUsd = 1,
            CountEstimateWhenCostUnknown = false,
        };
        var guard = new BudgetGuard(
            budgetStore,
            new CostCalculator(Options.Create(new PricingOptions()), Options.Create(options)),
            Options.Create(options),
            reviews: store
        );
        var context = new BudgetRunContext(
            work.TenantId,
            work.ProjectId,
            work.Id,
            null,
            "http-test",
            "unpriced",
            ModelTier.T0,
            ReviewRoundId: round.Id
        );
        for (var i = 0; i < 3; i++)
        {
            var decision = await guard.ReserveAsync(context, default);
            Assert.True(decision.Allowed);
            await guard.SettleAsync(
                decision.Reservation!,
                new(null, null, null, UsageSources.None, null, CostBasis.NoUsage),
                default
            );
        }
        var denied = await guard.ReserveAsync(context, default);
        Assert.False(denied.Allowed);
        Assert.Equal(BudgetScope.ReviewRound, denied.Block!.Budget.Scope);
        Assert.Equal(3, denied.Block.Budget.SpentUsd);
        Assert.Contains("cannot bypass", denied.Block.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.ReadCapAsync(work.TenantId, Guid.NewGuid(), work.Id, round.Id, default)
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.ReadCapAsync(Guid.NewGuid(), work.ProjectId, work.Id, round.Id, default)
        );
        var beforeHeartbeat = round.Version;
        Assert.True(await store.HeartbeatAsync(round.Id, "budget-test", default));
        await store.ReloadAsync(round, default);
        Assert.Equal(beforeHeartbeat, round.Version);
        round.Cancel(DateTime.UtcNow);
        await store.SaveAsync(default);
        Assert.False(await store.HeartbeatAsync(round.Id, "budget-test", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            guard.ReserveAsync(context, default)
        );
    }

    [Fact]
    public async Task Disabled_cost_tracking_refuses_review_even_when_other_budgets_are_disabled()
    {
        var options = new CostOptions { Enabled = false };
        var guard = new BudgetGuard(null!, null!, Options.Create(options));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            guard.ReserveAsync(
                new(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    null,
                    "http",
                    "model",
                    ModelTier.T0,
                    ReviewRoundId: Guid.NewGuid()
                ),
                default
            )
        );
    }

    [Fact]
    public void Round_budget_cannot_be_approved_or_reserved_with_a_bypass()
    {
        var budget = Budget.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            BudgetScope.ReviewRound,
            Guid.NewGuid().ToString("N"),
            DateTime.UtcNow
        );
        Assert.Throws<InvalidOperationException>(() =>
            budget.Approve("maintainer", "reason", DateTime.UtcNow)
        );
        Assert.False(
            budget.TryReserve(2, 1, null, DateTime.UtcNow, TimeSpan.FromMinutes(5), true).Reserved
        );
    }

    [Fact]
    public void Immutable_snapshot_hash_and_expired_lease_prevent_old_approval_and_paid_replay()
    {
        var now = DateTime.UtcNow;
        var round = ReviewRound.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            "ReviewFix",
            ReviewTestRig.Branch,
            new string('a', 40),
            "main",
            "[]",
            3,
            now
        );
        Assert.True(round.Claim("one", now, TimeSpan.FromMinutes(2)));
        Assert.False(round.Claim("one", now, TimeSpan.FromMinutes(2)));
        round.Prepare("{\"patch\":\"reviewed\"}", true, now, 1);
        Assert.False(round.Decide(new string('0', 64), "reviewer", true, now));
        Assert.Throws<InvalidOperationException>(() => round.Prepare("new artifact", true, now, 1));
        Assert.False(round.Decide(round.SnapshotHash!, "reviewer", true, now.AddHours(2)));
        round.ExpireApproval(now.AddHours(2));
        Assert.Equal(ReviewRoundState.Reporting, round.State);
        var crashed = ReviewRound.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            "ReviewFix",
            ReviewTestRig.Branch,
            new string('a', 40),
            "main",
            "[]",
            3,
            now
        );
        crashed.Claim("crashed", now, TimeSpan.FromMinutes(1));
        Assert.True(crashed.Claim("replacement", now.AddMinutes(2), TimeSpan.FromMinutes(1)));
        Assert.Equal(ReviewRoundState.Reporting, crashed.State);
        Assert.Contains("Interrupted", crashed.Outcome);
    }
}
