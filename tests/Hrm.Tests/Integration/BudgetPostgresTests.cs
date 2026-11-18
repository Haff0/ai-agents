using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Integration;

public sealed class BudgetPostgresTests
{
    private static EfBudgetStore Store(PostgresTestDatabase pg) =>
        new(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(pg.ConnectionString).Options,
            SystemTenantContext.Instance
        );

    private static BudgetTarget Target(string key, decimal cap = 3) =>
        new(DefaultIds.TenantId, DefaultIds.ProjectId, BudgetScope.Plan, key, cap, null);

    [IntegrationFact(PostgresTestDatabase.Env)]
    public async Task ConcurrentInitialReservationsNeverExceedLimit_ThenSettleReleaseAndReopen()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var target = Target("concurrency");
        var now = DateTime.UtcNow;
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 12)
                .Select(_ =>
                    Store(pg)
                        .TryReserveAsync(target, 1, now, TimeSpan.FromMinutes(10), false, default)
                )
        );
        Assert.Equal(3, results.Count(r => r.Reserved));
        await using (var db = pg.NewContext())
        {
            var budget = await db.Budgets.SingleAsync();
            Assert.Equal(3m, budget.ReservedUsd);
            Assert.Equal(3, budget.Runs);
        }
        await Store(pg).SettleAsync(target, 1, 0.25m, now, default);
        await Store(pg).ReleaseAsync(target, 1, now, default);
        Assert.True(
            (
                await Store(pg)
                    .TryReserveAsync(target, 1, now, TimeSpan.FromMinutes(10), false, default)
            ).Reserved
        );
        await using var verify = pg.NewContext();
        var stored = await verify.Budgets.SingleAsync();
        Assert.Equal(0.25m, stored.SpentUsd);
        Assert.Equal(2m, stored.ReservedUsd);
    }

    [IntegrationFact(PostgresTestDatabase.Env)]
    public async Task NewPlanCounterSeedsOnlyItsProject_AndExistingSpendPreventsReservation()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var otherProject = Guid.NewGuid();
        await using (var db = pg.NewContext())
        {
            db.Projects.Add(Project.Create(otherProject, DefaultIds.TenantId, "Other"));
            foreach (
                var (project, amount) in new[] { (DefaultIds.ProjectId, 1m), (otherProject, 10m) }
            )
            {
                var work = new WorkRequest(
                    Guid.NewGuid(),
                    DefaultIds.TenantId,
                    project,
                    "cost",
                    "d",
                    null,
                    null,
                    null
                );
                db.WorkRequests.Add(work);
                var run = AgentRun.Start(work.Id, "claude", "m", "T1", planId: "same-plan");
                run.RecordUsage(1, 1, amount, "cli");
                run.Complete("");
                db.AgentRuns.Add(run);
            }
            await db.SaveChangesAsync();
        }
        var result = await Store(pg)
            .TryReserveAsync(
                Target("same-plan", 2),
                1,
                DateTime.UtcNow,
                TimeSpan.FromMinutes(10),
                false,
                default
            );
        Assert.True(result.Reserved);
        Assert.Equal(1m, result.SpentUsd);
        Assert.Equal(2, result.Runs); // One historical run in this project plus this reservation.
        Assert.False(
            (
                await Store(pg)
                    .TryReserveAsync(
                        Target("same-plan", 2),
                        1,
                        DateTime.UtcNow,
                        TimeSpan.FromMinutes(10),
                        false,
                        default
                    )
            ).Reserved
        );
    }

    [IntegrationFact(PostgresTestDatabase.Env)]
    public async Task SubscriptionRunLimitIncludesHistoricalRunsWithoutDollarUsage()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        await using (var db = pg.NewContext())
        {
            var work = new WorkRequest(Guid.NewGuid(), "subscription", "d");
            db.WorkRequests.Add(work);
            for (var i = 0; i < 2; i++)
            {
                var run = AgentRun.Start(work.Id, "claude", "m", "T1", planId: "subscription");
                run.RecordUsage(100, 20, null, "cli", "subscription");
                run.Complete("");
                db.AgentRuns.Add(run);
            }
            await db.SaveChangesAsync();
        }
        var target = new BudgetTarget(
            DefaultIds.TenantId,
            DefaultIds.ProjectId,
            BudgetScope.Plan,
            "subscription",
            null,
            2
        );
        var result = await Store(pg)
            .TryReserveAsync(target, 0, DateTime.UtcNow, TimeSpan.FromMinutes(10), false, default);
        Assert.False(result.Reserved);
        Assert.Equal(2, result.Runs);
        Assert.Equal(0m, result.SpentUsd);
    }
}
