using System.Text.Json;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Notifications;
using Hrm.Application.Features.Projects;
using Hrm.Contracts.Events;
using Hrm.Domain.Cost;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Notifications;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Tests.Cost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Notifications;

public sealed class CostThresholdNotificationTests
{
    [Fact]
    public void Legacy_event_retains_work_request_json_and_message_fields_without_cost_ref()
    {
        var request = new NotificationWorkRequestRef(
            Guid.NewGuid(),
            "legacy <title>",
            "Completed",
            "https://hrm.example/request"
        );
        var evt = new NotificationEvent(
            1,
            Guid.NewGuid(),
            "WorkRequestCompleted",
            ThresholdTestData.Day,
            "legacy",
            Guid.NewGuid(),
            Guid.NewGuid(),
            request
        );
        using var json = JsonDocument.Parse(evt.ToJson());
        Assert.False(json.RootElement.TryGetProperty("costAlert", out _));
        Assert.Equal(
            request.Id,
            json.RootElement.GetProperty("workRequest").GetProperty("id").GetGuid()
        );
        var slack = JsonSerializer.Serialize(NotificationMessageFormatter.BuildSlack(evt));
        var teams = JsonSerializer.Serialize(NotificationMessageFormatter.BuildTeams(evt));
        Assert.Contains("Work request completed", slack);
        Assert.Contains(request.Id.ToString("D"), slack);
        Assert.Contains("Completed", teams);
        Assert.Contains("Open request", teams);
        Assert.DoesNotContain("Budget threshold", slack);
        Assert.True(evt.HasValidShape());
    }

    [Fact]
    public async Task Cost_payload_formats_without_fake_request_or_arbitrary_plan_text_and_delivery_refs_match()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(
            db,
            new BudgetSeed(id, Guid.NewGuid(), 81m) { PlanId = "opaque PlanId with private text" }
        );
        var subscription = await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "owner") { TenantWide = true }
        );
        await ThresholdTestData.Evaluator(db, tenant).EvaluateBudgetAsync(id, budget.Id, default);
        var delivery = await db.NotificationDeliveries.SingleAsync();
        var evt = NotificationEvent.FromJson(delivery.Payload)!;
        Assert.True(evt.HasValidShape());
        Assert.Null(evt.WorkRequest);
        AssertCostFormatting(evt, budget, delivery);
        Assert.True(
            await new CostAlertNotificationAuthorization(db).CanDeliverAsync(
                delivery,
                subscription,
                default
            )
        );
    }

    [Fact]
    public async Task Revoked_owner_is_cancelled_by_default_guard_in_manually_constructed_processor_before_sender()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "owner")
        );
        await ThresholdTestData.Evaluator(db, tenant).EvaluateBudgetAsync(id, budget.Id, default);
        (await db.ProjectMembers.SingleAsync()).ChangeRole(ProjectRole.Maintainer);
        await db.SaveChangesAsync();
        var sender = new ScriptedSender();
        var processor = new NotificationProcessor(
            db,
            sender,
            new NotificationOptions(),
            new ThresholdTestData.Clock()
        );
        var result = await processor.ProcessNextAsync(default);
        Assert.NotNull(result);
        Assert.Equal(NotificationDeliveryStatus.Cancelled, result!.Status);
        Assert.Equal(0, sender.Calls);
    }

    [Fact]
    public async Task Guard_rejects_saved_alert_mismatch_foreign_project_and_invalid_report_link()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        var subscription = await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "owner") { TenantWide = true }
        );
        await ThresholdTestData.Evaluator(db, tenant).EvaluateBudgetAsync(id, budget.Id, default);
        var original = await db.NotificationDeliveries.SingleAsync();
        var evt = NotificationEvent.FromJson(original.Payload)!;
        var guard = new CostAlertNotificationAuthorization(db);
        await AssertGuardMismatchesAsync(guard, evt, subscription);
        db.ProjectMembers.Remove(await db.ProjectMembers.SingleAsync());
        await db.SaveChangesAsync();
        Assert.False(await guard.CanDeliverAsync(original, subscription, default));
    }

    [Fact]
    public async Task Durable_report_link_survives_public_base_url_change_without_cancelling_or_rewriting_event()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        var rig = new NotificationRig();
        rig.Options.PublicBaseUrl = "https://old.example";
        await SeedProtectedSubscriptionAsync(db, budget, rig);
        var evaluator = EvaluatorWithNotificationOptions(db, tenant, rig.Options);
        await evaluator.EvaluateBudgetAsync(id, budget.Id, default);
        var original = await db.NotificationDeliveries.SingleAsync();
        var eventId = original.EventId;
        var payload = original.Payload;
        rig.Options.PublicBaseUrl = "https://new.example";
        await AssertSnapshotDeliveryAsync(db, rig, eventId, payload);
    }

    [Fact]
    public async Task Retry_keeps_same_event_but_rechecks_current_permission_before_second_attempt()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "owner")
        );
        await ThresholdTestData.Evaluator(db, tenant).EvaluateBudgetAsync(id, budget.Id, default);
        var eventId = (await db.NotificationDeliveries.SingleAsync()).EventId;
        var sender = new ScriptedSender
        {
            Behavior = (_, _, _) => Task.FromResult(SendResult.Retry("temporary")),
        };
        await AssertFirstRetryAsync(db, sender);
        (await db.ProjectMembers.SingleAsync()).ChangeRole(ProjectRole.Viewer);
        await db.SaveChangesAsync();
        var retry = new NotificationProcessor(
            db,
            sender,
            new NotificationOptions(),
            new ThresholdTestData.Clock(ThresholdTestData.Day.AddDays(1))
        );
        Assert.Equal(
            NotificationDeliveryStatus.Cancelled,
            (await retry.ProcessNextAsync(default))!.Status
        );
        Assert.Equal(1, sender.Calls);
        Assert.Equal(eventId, (await db.NotificationDeliveries.SingleAsync()).EventId);
    }

    [Fact]
    public async Task Malformed_cost_shape_and_legacy_type_row_with_cost_payload_are_rejected_before_decrypt()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 81m));
        var subscription = await ThresholdTestData.AddSubscriberAsync(
            db,
            new SubscriberSeed(id, budget.ProjectId, "owner")
        );
        await ThresholdTestData.Evaluator(db, tenant).EvaluateBudgetAsync(id, budget.Id, default);
        var original = await db.NotificationDeliveries.SingleAsync();
        var evt = NotificationEvent.FromJson(original.Payload)!;
        var protector = new CountingProtector();
        var rig = new NotificationRig();
        var sender = new HttpNotificationSender(
            new FakeHttpClientFactory(rig.Handler),
            protector,
            rig.Policy,
            rig.Options
        );
        await AssertMalformedRejectionsAsync(sender, evt, subscription);
        Assert.Equal(0, protector.UnprotectCalls);
        Assert.Empty(rig.Handler.Calls);
    }

    [Fact]
    public async Task New_subscription_type_requires_configure_while_legacy_keeps_maintainer_permission()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id, "maintainer");
        await using var db = ThresholdTestData.NewDb(tenant);
        var budget = await ThresholdTestData.SeedAsync(db, new BudgetSeed(id, Guid.NewGuid(), 0m));
        db.ProjectMembers.Add(
            ProjectMember.Create(budget.ProjectId, id, "maintainer", ProjectRole.Maintainer)
        );
        await db.SaveChangesAsync();
        var rig = new NotificationRig();
        var service = SubscriptionService(db, tenant, rig);
        var input = new CreateSubscriptionInput(
            NotificationChannelKind.Webhook,
            "https://hooks.example.com/notify",
            [nameof(NotificationEventType.BudgetThresholdCrossed)],
            budget.ProjectId,
            "threshold"
        );
        await AssertMaintainerPermissionsAsync(service, input);
        (await db.ProjectMembers.SingleAsync()).ChangeRole(ProjectRole.Owner);
        await db.SaveChangesAsync();
        Assert.Equal(
            SubscriptionOutcome.Created,
            (await service.CreateAsync(input, default)).Outcome
        );
    }

    private static NotificationDelivery Delivery(
        NotificationEvent evt,
        NotificationSubscription subscription,
        string? type = null
    ) =>
        NotificationDelivery.Create(
            Guid.NewGuid(),
            evt.TenantId,
            subscription.Id,
            evt.EventId,
            null,
            type ?? evt.Type,
            evt.ToJson(),
            evt.OccurredUtc
        );

    private sealed class CountingProtector : INotificationSecretProtector
    {
        public bool IsConfigured => true;
        public int UnprotectCalls { get; private set; }

        public string Protect(string plaintext, string purpose) =>
            throw new NotSupportedException();

        public string Unprotect(string protectedValue, string purpose)
        {
            UnprotectCalls++;
            throw new InvalidOperationException("Unexpected decrypt.");
        }
    }

    private sealed class NoopProvisioner : ITenantProvisioner
    {
        public Task EnsureAsync(Guid tenantId, CancellationToken ct) => Task.CompletedTask;
    }

    private static void AssertCostFormatting(
        NotificationEvent evt,
        Budget budget,
        NotificationDelivery delivery
    )
    {
        var slack = JsonSerializer.Serialize(NotificationMessageFormatter.BuildSlack(evt));
        var teams = JsonSerializer.Serialize(NotificationMessageFormatter.BuildTeams(evt));
        Assert.Contains(budget.ProjectId.ToString("D"), slack);
        Assert.Contains("Threshold", teams);
        Assert.DoesNotContain(budget.ScopeKey, delivery.Payload);
        Assert.DoesNotContain(budget.ScopeKey, slack);
        Assert.DoesNotContain("Request:", slack);
        Assert.DoesNotContain("Open request", teams);
    }

    private static async Task AssertGuardMismatchesAsync(
        CostAlertNotificationAuthorization guard,
        NotificationEvent evt,
        NotificationSubscription subscription
    )
    {
        await AssertIdentityMismatchesAsync(guard, evt, subscription);
        await AssertPayloadMismatchesAsync(guard, evt, subscription);
    }

    private static async Task AssertIdentityMismatchesAsync(
        CostAlertNotificationAuthorization guard,
        NotificationEvent evt,
        NotificationSubscription subscription
    )
    {
        var foreign = evt with { ProjectId = Guid.NewGuid() };
        Assert.False(
            await guard.CanDeliverAsync(Delivery(foreign, subscription), subscription, default)
        );
        var changed = evt with { CostAlert = evt.CostAlert! with { SpentUsd = 99m } };
        Assert.False(
            await guard.CanDeliverAsync(Delivery(changed, subscription), subscription, default)
        );
    }

    private static async Task AssertPayloadMismatchesAsync(
        CostAlertNotificationAuthorization guard,
        NotificationEvent evt,
        NotificationSubscription subscription
    )
    {
        var wrongLink = evt with
        {
            CostAlert = evt.CostAlert! with
            {
                Link = "https://foreign.example/wrong-route?groupBy=project",
            },
        };
        Assert.False(
            await guard.CanDeliverAsync(Delivery(wrongLink, subscription), subscription, default)
        );
        var legacy = evt with { Type = "WorkRequestCompleted" };
        Assert.False(
            await guard.CanDeliverAsync(
                Delivery(legacy, subscription, "WorkRequestCompleted"),
                subscription,
                default
            )
        );
    }

    private static async Task SeedProtectedSubscriptionAsync(
        AppDbContext db,
        Budget budget,
        NotificationRig rig
    )
    {
        db.ProjectMembers.Add(
            ProjectMember.Create(budget.ProjectId, budget.TenantId, "owner", ProjectRole.Owner)
        );
        var subscription = NotificationSubscription.Create(
            Guid.NewGuid(),
            budget.TenantId,
            budget.ProjectId,
            NotificationChannelKind.Webhook,
            "cost",
            "hooks.example.com",
            rig.Protector.Protect(
                "https://hooks.example.com/notify",
                NotificationSecretPurposes.Url
            ),
            rig.Protector.Protect("whsec_fixture", NotificationSecretPurposes.Secret),
            [NotificationEventType.BudgetThresholdCrossed],
            "owner",
            ThresholdTestData.Day
        );
        db.NotificationSubscriptions.Add(subscription);
        await db.SaveChangesAsync();
    }

    private static EfCostThresholdEvaluator EvaluatorWithNotificationOptions(
        AppDbContext db,
        AmbientTenantContext tenant,
        NotificationOptions options
    )
    {
        return new EfCostThresholdEvaluator(
            new CostThresholdTenantSession(db, tenant),
            new CostThresholdRuntime(
                new CostThresholdOptions(),
                options,
                new ThresholdTestData.Clock(),
                AllowInMemoryForTests: true
            ),
            NullLogger<EfCostThresholdEvaluator>.Instance
        );
    }

    private static async Task AssertSnapshotDeliveryAsync(
        AppDbContext db,
        NotificationRig rig,
        Guid eventId,
        string payload
    )
    {
        var processor = new NotificationProcessor(
            db,
            rig.NewSender(),
            rig.Options,
            new ThresholdTestData.Clock()
        );
        Assert.Equal(
            NotificationDeliveryStatus.Delivered,
            (await processor.ProcessNextAsync(default))!.Status
        );
        Assert.Single(rig.Handler.Calls);
        var sent = NotificationEvent.FromJson(rig.Handler.Calls[0].BodyText)!;
        Assert.Equal(eventId, sent.EventId);
        Assert.Equal("https://old.example/api/reports/cost?groupBy=project", sent.CostAlert!.Link);
        Assert.Equal(payload, (await db.NotificationDeliveries.SingleAsync()).Payload);
    }

    private static async Task AssertFirstRetryAsync(AppDbContext db, ScriptedSender sender)
    {
        var processor = new NotificationProcessor(
            db,
            sender,
            new NotificationOptions(),
            new ThresholdTestData.Clock(),
            jitter: () => 0
        );
        Assert.Equal(
            NotificationDeliveryStatus.Pending,
            (await processor.ProcessNextAsync(default))!.Status
        );
    }

    private static async Task AssertMalformedRejectionsAsync(
        HttpNotificationSender sender,
        NotificationEvent evt,
        NotificationSubscription subscription
    )
    {
        var malformed = evt with
        {
            CostAlert = evt.CostAlert! with { Link = "javascript:alert(1)" },
        };
        Assert.False(malformed.HasValidShape());
        Assert.Equal(
            SendOutcome.Permanent,
            (
                await sender.SendAsync(Delivery(malformed, subscription), subscription, default)
            ).Outcome
        );
        await AssertLegacyTypeRowsAsync(sender, evt, subscription);
        Assert.False(
            (evt with { CostAlert = evt.CostAlert! with { PeriodEndUtc = null } }).HasValidShape()
        );
    }

    private static async Task AssertLegacyTypeRowsAsync(
        HttpNotificationSender sender,
        NotificationEvent evt,
        NotificationSubscription subscription
    )
    {
        var wrongType = Delivery(evt, subscription, "WorkRequestCompleted");
        Assert.Equal(
            SendOutcome.Permanent,
            (await sender.SendAsync(wrongType, subscription, default)).Outcome
        );
        var legacy = evt with { Type = "WorkRequestCompleted" };
        var forged = Delivery(legacy, subscription, "WorkRequestCompleted");
        Assert.Equal(
            SendOutcome.Permanent,
            (await sender.SendAsync(forged, subscription, default)).Outcome
        );
    }

    private static NotificationSubscriptionService SubscriptionService(
        AppDbContext db,
        AmbientTenantContext tenant,
        NotificationRig rig
    )
    {
        var projects = new ProjectRepository(db, tenant, new NoopProvisioner());
        var access = new ProjectAccess(projects, tenant, Options.Create(new TenancyOptions()));
        return new NotificationSubscriptionService(
            new NotificationSubscriptionRepository(db),
            access,
            projects,
            tenant,
            rig.Protector,
            rig.Policy,
            rig.Options,
            new ThresholdTestData.Clock()
        );
    }

    private static async Task AssertMaintainerPermissionsAsync(
        NotificationSubscriptionService service,
        CreateSubscriptionInput input
    )
    {
        Assert.Equal(
            SubscriptionOutcome.Forbidden,
            (await service.CreateAsync(input, default)).Outcome
        );
        Assert.Equal(
            SubscriptionOutcome.Created,
            (
                await service.CreateAsync(
                    input with
                    {
                        EventTypes = [nameof(NotificationEventType.WorkRequestCompleted)],
                    },
                    default
                )
            ).Outcome
        );
    }
}
