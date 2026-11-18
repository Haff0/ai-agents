using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;
using Hrm.Application.Features.Schedules;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Schedules;

public sealed class ScheduleBudgetTests
{
    private static BudgetRunContext Context(ScheduleRig rig, Guid work) =>
        new(rig.TenantId, rig.ProjectId, work, null, "test-cli", "unknown", ModelTier.T2);

    [Fact]
    public async Task GenericApprovalCannotBypassScheduledCap_UnknownUsageChargesEstimateAndRollbackReleasesClaims()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create(perRun: 1.5m);
        var run = await rig.Fire(s.Id, "first");
        using var scope = rig.Scope();
        var sp = scope.ServiceProvider;
        var store = sp.GetRequiredService<IBudgetStore>();
        var guard = sp.GetRequiredService<IBudgetGuard>();
        var context = Context(rig, run.WorkRequestId!.Value);
        await store.ApproveRequestAsync(
            rig.TenantId,
            rig.ProjectId,
            context.WorkRequestId,
            "owner",
            null,
            rig.Time.GetUtcNow().UtcDateTime,
            default
        );
        var allowed = await guard.ReserveAsync(context, default);
        Assert.True(allowed.Allowed);
        await guard.SettleAsync(
            allowed.Reservation!,
            new(null, null, null, UsageSources.None, null, CostBasis.NoUsage),
            default
        );
        var blocked = await guard.ReserveAsync(context, default);
        Assert.False(blocked.Allowed);
        Assert.Equal(BudgetScope.ScheduledRequest, blocked.Block!.Budget.Scope);
        using var check = rig.Scope();
        var budgets = await check
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .Budgets.ToListAsync();
        Assert.Equal(1m, budgets.Single(b => b.Scope == BudgetScope.ScheduledRequest).SpentUsd);
        Assert.All(budgets, b => Assert.Equal(0, b.ReservedUsd));
    }

    [Fact]
    public async Task SharedMonthlyCounterBlocksLaterRequestAfterActualCostExceedsEstimate()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create(perRun: 1.5m, perMonth: 3);
        var first = await rig.Fire(s.Id, "first");
        using var scope = rig.Scope();
        var guard = scope.ServiceProvider.GetRequiredService<IBudgetGuard>();
        var pending = await guard.ReserveAsync(Context(rig, first.WorkRequestId!.Value), default);
        await rig.SetStatus(first.WorkRequestId.Value);
        var second = await rig.Fire(s.Id, "second");
        Assert.NotNull(second.WorkRequestId);
        await guard.SettleAsync(
            pending.Reservation!,
            new(null, null, 2.5m, UsageSources.Cli, null, CostBasis.Priced),
            default
        );
        using var secondScope = rig.Scope();
        var blocked = await secondScope
            .ServiceProvider.GetRequiredService<IBudgetGuard>()
            .ReserveAsync(Context(rig, second.WorkRequestId!.Value), default);
        Assert.False(blocked.Allowed);
        Assert.Equal(BudgetScope.ScheduleMonth, blocked.Block!.Budget.Scope);
        using var check = rig.Scope();
        var budgets = await check
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .Budgets.ToListAsync();
        Assert.All(budgets, b => Assert.Equal(0, b.ReservedUsd));
    }

    [Fact]
    public async Task SnapshotSurvivesConfigurationChangeAndMonthRollover_AndDisabledTrackingRefusesResume()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create(perRun: 2, perMonth: 10);
        var run = await rig.Fire(s.Id, "first");
        var current = await rig.Load(s.Id);
        using (var edit = rig.Scope())
            await edit
                .ServiceProvider.GetRequiredService<ScheduleManagement>()
                .PatchAsync(
                    s.Id,
                    new(current.Revision, MaxBudgetPerRun: 10, MaxBudgetPerMonth: 20),
                    default
                );
        rig.Time.Advance(TimeSpan.FromDays(15));
        using var scope = rig.Scope();
        var w = await scope
            .ServiceProvider.GetRequiredService<IWorkRepository>()
            .GetAsync(run.WorkRequestId!.Value, default);
        Assert.Equal(2, w!.ScheduleBudgetPerRun);
        Assert.Equal(10, w.ScheduleBudgetPerMonth);
        Assert.Equal(10, w.ScheduleBudgetMonthUtc!.Value.Month);
        rig.Services.GetRequiredService<IOptions<CostOptions>>().Value.Enabled = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope
                .ServiceProvider.GetRequiredService<IBudgetGuard>()
                .ReserveAsync(Context(rig, w.Id), default)
        );
    }

    [Theory]
    [InlineData(BudgetScope.ScheduledRequest)]
    [InlineData(BudgetScope.ScheduleMonth)]
    public void DomainCounterRejectsApprovalAndBypassFlag(BudgetScope scope)
    {
        var b = Budget.Create(Guid.NewGuid(), Guid.NewGuid(), scope, "key", DateTime.UtcNow);
        Assert.Throws<InvalidOperationException>(() => b.Approve("owner", null, DateTime.UtcNow));
        Assert.False(
            b.TryReserve(
                2,
                1,
                null,
                DateTime.UtcNow,
                TimeSpan.FromMinutes(1),
                bypassLimits: true
            ).Reserved
        );
    }

    [Fact]
    public async Task BudgetOverrideAndNewRequestRetryCannotDiscardScheduledCaps()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        var s = await rig.Create();
        var run = await rig.Fire(s.Id, "first");
        await rig.SetStatus(run.WorkRequestId!.Value, failed: true);
        using var scope = rig.Scope();
        var sp = scope.ServiceProvider;
        var approval = await sp.GetRequiredService<ApproveBudgetHandler>()
            .HandleAsync(run.WorkRequestId.Value, "owner", null, "test", default);
        Assert.Equal(LifecycleOutcome.Conflict, approval.Outcome);
        var handler = sp.GetRequiredService<RetryWorkRequestHandler>();
        Assert.Equal(
            LifecycleOutcome.Conflict,
            (
                await handler.HandleAsync(
                    run.WorkRequestId.Value,
                    RetryMode.NewRequest,
                    "test",
                    default
                )
            ).Outcome
        );
        Assert.Equal(
            LifecycleOutcome.Ok,
            (
                await handler.HandleAsync(
                    run.WorkRequestId.Value,
                    RetryMode.Requeue,
                    "test",
                    default
                )
            ).Outcome
        );
        Assert.Equal(
            s.Id,
            (
                await sp.GetRequiredService<IWorkRepository>()
                    .GetAsync(run.WorkRequestId.Value, default)
            )!.ScheduleId
        );
    }
}
