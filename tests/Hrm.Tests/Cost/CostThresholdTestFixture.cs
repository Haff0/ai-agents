using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Cost;

internal static class ThresholdTestData
{
    internal static readonly DateTime Day = new(2026, 10, 30, 0, 0, 0, DateTimeKind.Utc);

    internal sealed class Clock(DateTime? day = null) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new((day ?? Day).AddHours(12));
    }

    internal static AppDbContext NewDb(ITenantContext tenant) =>
        new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options,
            tenant
        );

    internal static EfCostThresholdEvaluator Evaluator(
        AppDbContext db,
        ITenantContext tenant,
        EvaluatorSettings? settings = null
    ) =>
        new(
            new CostThresholdTenantSession(db, tenant),
            new CostThresholdRuntime(
                settings?.Options ?? new(),
                new NotificationOptions(),
                settings?.Clock ?? new Clock(),
                settings?.AllowInMemory ?? true
            ),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EfCostThresholdEvaluator>.Instance
        );

    internal static async Task<Budget> SeedAsync(AppDbContext db, BudgetSeed seed)
    {
        var date = seed.Day ?? Day;
        if (!await db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Id == seed.TenantId))
            db.Tenants.Add(Tenant.Create(seed.TenantId, "threshold test"));
        if (!await db.Projects.IgnoreQueryFilters().AnyAsync(p => p.Id == seed.ProjectId))
            db.Projects.Add(Project.Create(seed.ProjectId, seed.TenantId, "threshold test"));
        var budget = Budget.Create(
            seed.TenantId,
            seed.ProjectId,
            seed.PlanId is null ? BudgetScope.Day : BudgetScope.Plan,
            seed.PlanId
                ?? date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            date,
            seed.PlanId is null ? date : null,
            seed.PlanId is null ? date.AddDays(1) : null,
            seed.BudgetId
        );
        budget.TryReserve(0m, 100m, null, date, TimeSpan.FromMinutes(1));
        budget.Settle(0m, seed.SpentUsd, date);
        db.Budgets.Add(budget);
        await db.SaveChangesAsync();
        return budget;
    }

    internal static async Task<NotificationSubscription> AddSubscriberAsync(
        AppDbContext db,
        SubscriberSeed seed
    )
    {
        db.ProjectMembers.Add(
            ProjectMember.Create(seed.ProjectId, seed.TenantId, seed.Subject, seed.Role)
        );
        var subscription = NotificationSubscription.Create(
            Guid.NewGuid(),
            seed.TenantId,
            seed.TenantWide ? null : seed.ProjectId,
            NotificationChannelKind.Webhook,
            "cost test",
            "hooks.example.com",
            "protected-url",
            "protected-secret",
            seed.Events ?? [NotificationEventType.BudgetThresholdCrossed],
            seed.Subject,
            Day
        );
        db.NotificationSubscriptions.Add(subscription);
        await db.SaveChangesAsync();
        return subscription;
    }
}

internal sealed record EvaluatorSettings(
    CostThresholdOptions? Options = null,
    TimeProvider? Clock = null,
    bool AllowInMemory = true
);

internal sealed record BudgetSeed(Guid TenantId, Guid ProjectId, decimal SpentUsd)
{
    public DateTime? Day { get; init; }
    public string? PlanId { get; init; }
    public Guid? BudgetId { get; init; }
}

internal sealed record SubscriberSeed(Guid TenantId, Guid ProjectId, string Subject)
{
    public ProjectRole Role { get; init; } = ProjectRole.Owner;
    public bool TenantWide { get; init; }
    public NotificationEventType[]? Events { get; init; }
}
