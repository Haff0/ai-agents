using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Contracts.Events;
using Hrm.Domain.Cost;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Cost;

/// <summary>InMemory explicit không thay thế transaction, unique constraints hoặc RLS PostgreSQL.</summary>
public sealed class CostThresholdPersistenceTests
{
    [Fact]
    public async Task Dedupe_survives_new_evaluator_and_new_period_creates_distinct_alert_audit_and_delivery()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        var owner = await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(budget.TenantId, budget.ProjectId, "owner")
        );
        var first = await ThresholdTestData
            .Evaluator(db, tenant)
            .EvaluateBudgetAsync(id, budget.Id, default);
        AssertCreated(first);
        await AssertDurableReplayAsync(db, tenant, budget, owner);
        await AssertNextPeriodAsync(db, tenant, budget);
    }

    [Fact]
    public async Task Project_disabled_override_does_not_fallback_and_new_policy_threshold_does_not_reset_old_alert()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 90m));
        var disabled = await SeedPoliciesAsync(db, budget);
        var evaluator = ThresholdTestData.Evaluator(db, tenant);
        Assert.Equal(
            "policy_disabled",
            (await evaluator.EvaluateBudgetAsync(id, budget.Id, default)).Reason
        );
        Assert.Empty(await db.CostAlerts.ToListAsync());
        db.CostPolicies.Remove(await db.CostPolicies.SingleAsync(p => p.Id == disabled.Id));
        await db.SaveChangesAsync();
        Assert.Equal(
            2,
            (await evaluator.EvaluateBudgetAsync(id, budget.Id, default)).AlertsCreated
        );
        await AssertChangedThresholdsAsync(db, evaluator, budget);
    }

    [Fact]
    public async Task No_recipients_still_records_alert_and_only_explicit_current_owner_opt_in_receives_delivery()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "viewer") { Role = ProjectRole.Viewer }
        );
        await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "maintainer") { Role = ProjectRole.Maintainer }
        );
        var owner = await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "owner") { TenantWide = true }
        );
        await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "legacy")
            {
                Events = [NotificationEventType.WorkRequestCompleted],
            }
        );
        var result = await ThresholdTestData
            .Evaluator(db, tenant)
            .EvaluateBudgetAsync(id, budget.Id, default);
        Assert.Equal(1, result.AlertsCreated);
        Assert.Equal(1, result.DeliveriesCreated);
        Assert.Equal(owner.Id, (await db.NotificationDeliveries.SingleAsync()).SubscriptionId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Legacy_and_revoked_subscriptions_do_not_consume_qualified_input_bound(
        bool includeOwner
    )
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        await SeedIneligibleSubscriptionsAsync(db, budget);
        var owner = includeOwner
            ? await ThresholdTestData.AddSubscriberAsync(
                db,
                new SubscriberSeed(id, budget.ProjectId, "eligible")
            )
            : null;
        var result = await ThresholdTestData
            .Evaluator(
                db,
                tenant,
                new EvaluatorSettings(
                    Options: new CostThresholdOptions { MaxSubscriptionsPerAlert = 1 }
                )
            )
            .EvaluateBudgetAsync(id, budget.Id, default);
        Assert.Equal(1, result.AlertsCreated);
        Assert.Equal(includeOwner ? 1 : 0, result.DeliveriesCreated);
        if (owner is not null)
            Assert.Equal(owner.Id, (await db.NotificationDeliveries.SingleAsync()).SubscriptionId);
        else
            Assert.Empty(await db.NotificationDeliveries.ToListAsync());
        Assert.Single(await db.AuditEntries.ToListAsync());
    }

    [Fact]
    public async Task Input_overflow_does_not_close_dedupe_and_replay_succeeds_after_input_is_bounded()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "one")
        );
        var second = await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "two")
        );
        var evaluator = ThresholdTestData.Evaluator(
            db,
            tenant,
            new EvaluatorSettings(
                Options: new CostThresholdOptions { MaxSubscriptionsPerAlert = 1 }
            )
        );
        await AssertInputLimitAsync(db, evaluator, budget);
        db.NotificationSubscriptions.Remove(
            await db.NotificationSubscriptions.SingleAsync(s => s.Id == second.Id)
        );
        await db.SaveChangesAsync();
        Assert.Equal(
            1,
            (await evaluator.EvaluateBudgetAsync(id, budget.Id, default)).AlertsCreated
        );
    }

    [Fact]
    public async Task Tenant_provider_and_pagination_guards_do_not_leak_other_tenant()
    {
        var tenant = new AmbientTenantContext();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        tenant.SetSystem();
        await using var db = ThresholdTestData.NewDb(tenant);
        var first = await ThresholdTestData.SeedAsync(db, new BudgetSeed(a, Guid.NewGuid(), 81m));
        var foreign = await ThresholdTestData.SeedAsync(db, new BudgetSeed(b, Guid.NewGuid(), 81m));
        tenant.SetTenant(a);
        await AssertProductionGuardAsync(db, tenant, first);
        var evaluator = ThresholdTestData.Evaluator(db, tenant);
        Assert.Equal(
            "source_not_found",
            (await evaluator.EvaluateBudgetAsync(a, foreign.Id, default)).Reason
        );
        var page = await evaluator.ReadBudgetPageAsync(a, null, 1, default);
        Assert.Equal(new[] { first.Id }, page.BudgetIds);
        Assert.False(page.HasMore);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            evaluator.EvaluateBudgetAsync(b, foreign.Id, default)
        );
        tenant.SetSystem();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            evaluator.EvaluateBudgetAsync(a, first.Id, default)
        );
    }

    private static void AssertCreated(CostThresholdEvaluationResult first)
    {
        Assert.Equal(CostThresholdEvaluationStatus.Created, first.Status);
        Assert.Equal(1, first.AlertsCreated);
        Assert.Equal(1, first.DeliveriesCreated);
    }

    private static async Task AssertDurableReplayAsync(
        AppDbContext db,
        AmbientTenantContext tenant,
        Budget budget,
        NotificationSubscription owner
    )
    {
        Assert.Equal(
            CostThresholdEvaluationStatus.NoChange,
            (
                await ThresholdTestData
                    .Evaluator(db, tenant)
                    .EvaluateBudgetAsync(budget.TenantId, budget.Id, default)
            ).Status
        );
        Assert.Single(await db.CostAlerts.ToListAsync());
        Assert.Single(await db.AuditEntries.ToListAsync());
        var delivery = await db.NotificationDeliveries.SingleAsync();
        var evt = NotificationEvent.FromJson(delivery.Payload)!;
        Assert.True(evt.HasValidShape());
        Assert.Null(evt.WorkRequest);
        Assert.Equal(delivery.EventId, evt.CostAlert!.Id);
        Assert.Equal("/api/reports/cost?groupBy=project", evt.CostAlert.Link);
        Assert.Equal("system", (await db.AuditEntries.SingleAsync()).ActorType);
        Assert.Equal(owner.Id, delivery.SubscriptionId);
    }

    private static async Task AssertNextPeriodAsync(
        AppDbContext db,
        AmbientTenantContext tenant,
        Budget budget
    )
    {
        var future = await ThresholdTestData.SeedAsync(
            db,
            new BudgetSeed(budget.TenantId, budget.ProjectId, 81m)
            {
                Day = ThresholdTestData.Day.AddDays(1),
            }
        );
        Assert.Equal(
            1,
            (
                await ThresholdTestData
                    .Evaluator(
                        db,
                        tenant,
                        new EvaluatorSettings(
                            Clock: new ThresholdTestData.Clock(ThresholdTestData.Day.AddDays(1))
                        )
                    )
                    .EvaluateBudgetAsync(budget.TenantId, future.Id, default)
            ).AlertsCreated
        );
        Assert.Equal(2, await db.CostAlerts.CountAsync());
        Assert.Equal(2, await db.AuditEntries.CountAsync());
    }

    private static async Task<CostPolicy> SeedPoliciesAsync(AppDbContext db, Budget budget)
    {
        db.CostPolicies.Add(
            CostPolicy.Create(
                new CostPolicyDefinition(budget.TenantId, null, [50, 80, 100]),
                ThresholdTestData.Day
            )
        );
        var disabled = CostPolicy.Create(
            new CostPolicyDefinition(budget.TenantId, budget.ProjectId, [80, 100], Enabled: false),
            ThresholdTestData.Day
        );
        db.CostPolicies.Add(disabled);
        await db.SaveChangesAsync();
        return disabled;
    }

    private static async Task AssertChangedThresholdsAsync(
        AppDbContext db,
        EfCostThresholdEvaluator evaluator,
        Budget budget
    )
    {
        var policy = await db.CostPolicies.SingleAsync();
        db.CostPolicies.Remove(policy);
        db.CostPolicies.Add(
            CostPolicy.Create(
                new CostPolicyDefinition(budget.TenantId, budget.ProjectId, [80, 90, 100]),
                ThresholdTestData.Day
            )
        );
        await db.SaveChangesAsync();
        Assert.Equal(
            1,
            (await evaluator.EvaluateBudgetAsync(budget.TenantId, budget.Id, default)).AlertsCreated
        );
        Assert.Equal(3, await db.CostAlerts.CountAsync());
        Assert.Empty(await db.NotificationDeliveries.ToListAsync());
        Assert.Equal(3, await db.AuditEntries.CountAsync());
    }

    private static async Task SeedIneligibleSubscriptionsAsync(AppDbContext db, Budget budget)
    {
        for (var i = 0; i < 4; i++)
        {
            await ThresholdTestData.AddSubscriberAsync(
                db,
                new SubscriberSeed(budget.TenantId, budget.ProjectId, "legacy-" + i)
                {
                    Events = [NotificationEventType.WorkRequestCompleted],
                }
            );
            await ThresholdTestData.AddSubscriberAsync(
                db,
                new SubscriberSeed(budget.TenantId, budget.ProjectId, "revoked-" + i)
                {
                    Role = ProjectRole.Viewer,
                }
            );
        }
    }

    private static async Task AssertInputLimitAsync(
        AppDbContext db,
        EfCostThresholdEvaluator evaluator,
        Budget budget
    )
    {
        Assert.Equal(
            "input_limit",
            (await evaluator.EvaluateBudgetAsync(budget.TenantId, budget.Id, default)).Reason
        );
        Assert.Empty(await db.CostAlerts.ToListAsync());
        Assert.Empty(await db.AuditEntries.ToListAsync());
        Assert.Empty(await db.NotificationDeliveries.ToListAsync());
    }

    private static async Task AssertProductionGuardAsync(
        AppDbContext db,
        AmbientTenantContext tenant,
        Budget first
    )
    {
        var production = ThresholdTestData.Evaluator(
            db,
            tenant,
            new EvaluatorSettings(AllowInMemory: false)
        );
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            production.EvaluateBudgetAsync(first.TenantId, first.Id, default)
        );
    }
}
