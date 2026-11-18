using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Preview;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Preview;

public sealed class PlanPreviewTests
{
    [Fact]
    public async Task PreviewIsCachedWithoutExecutionReservationSpendOrWorkRequest()
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        var first = await rig.Preview();
        var cached = await rig.Preview();
        Assert.Equal(first.Id, cached.Id);
        Assert.True(cached.CacheHit);
        Assert.Single(first.Packages);
        Assert.Equal("deterministic", first.PlanningSource);
        Assert.Equal(0, first.PlanningCostUsd);
        Assert.Empty(rig.Model.Calls);
        Assert.Equal(0, rig.Bomb.Calls);
        Assert.True(first.EstimatedCostMin <= first.EstimatedCostMax);
        Assert.InRange((first.ExpiresUtc - rig.Time.GetUtcNow().UtcDateTime).TotalMinutes, 29, 30);
        using var scope = rig.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Single(await db.PlanPreviews.ToListAsync());
        Assert.Empty(await db.WorkRequests.ToListAsync());
        Assert.Empty(await db.AgentRuns.ToListAsync());
        Assert.Empty(await db.Budgets.ToListAsync());
        Assert.Empty(await db.Set<OutboxMessage>().ToListAsync());
    }

    [Fact]
    public async Task ConfirmationValidatesHashOwnerTenantAndExpiry_ThenCopiesSnapshotIntoQueuedRequest()
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        var preview = await rig.Preview();
        using var scope = rig.Scope();
        var service = scope.ServiceProvider.GetRequiredService<IPlanPreviewService>();
        var changed = await Assert.ThrowsAsync<PreviewException>(() =>
            service.ConfirmAsync(rig.Request("Changed"), preview.Id, default)
        );
        Assert.Equal(409, changed.StatusCode);
        using (var other = rig.Scope("other-owner"))
        {
            var error = await Assert.ThrowsAsync<PreviewException>(() =>
                other
                    .ServiceProvider.GetRequiredService<IPlanPreviewService>()
                    .GetAsync(rig.ProjectId, preview.Id, default)
            );
            Assert.Equal(404, error.StatusCode);
        }
        var command = rig.Request() with { PreviewId = preview.Id };
        var id = await scope
            .ServiceProvider.GetRequiredService<CreateWorkRequestHandler>()
            .HandleAsync(command, "test", default);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = await db.WorkRequests.SingleAsync(w => w.Id == id);
        Assert.Equal(preview.Id, work.PreviewId);
        Assert.Equal(preview.Plan, work.PreviewPlan);
        Assert.Equal(WorkRequestStatus.Queued, work.Status);
        rig.Time.Advance(TimeSpan.FromMinutes(31));
        var expired = await Assert.ThrowsAsync<PreviewException>(() =>
            service.ConfirmAsync(rig.Request(), preview.Id, default)
        );
        Assert.Equal(410, expired.StatusCode);
        Assert.Equal(preview.Plan, work.PreviewPlan);
    }

    [Fact]
    public async Task PendingConcurrentGenerationDoesNotDoubleCallModel()
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        rig.EnableModel();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Model.Behavior = async (r, ct) =>
        {
            started.SetResult();
            await finish.Task.WaitAsync(ct);
            return new("1. Implement carefully.", new(10, 10), r.Model);
        };
        var first = rig.Preview();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pending = await Assert.ThrowsAsync<PreviewException>(() => rig.Preview());
        Assert.Equal(409, pending.StatusCode);
        finish.SetResult();
        var done = await first;
        Assert.Equal(done.Id, (await rig.Preview()).Id);
        Assert.Single(rig.Model.Calls);
        Assert.NotNull(done.PlanningCostUsd);
        Assert.Equal("preview-http", done.PlanningSource);
    }

    [Fact]
    public async Task CapacityExpiryAndCleanupRemainBounded()
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        rig.Services.GetRequiredService<IOptions<PreviewOptions>>().Value.MaxStoredPerProject = 1;
        var first = await rig.Preview();
        var capacity = await Assert.ThrowsAsync<PreviewException>(() =>
            rig.Preview(rig.Request("Second"))
        );
        Assert.Equal(429, capacity.StatusCode);
        rig.Time.Advance(TimeSpan.FromDays(2));
        var next = await rig.Preview(rig.Request("Second"));
        Assert.NotEqual(first.Id, next.Id);
        using var scope = rig.Scope();
        Assert.Single(
            await scope
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .PlanPreviews.ToListAsync()
        );
    }

    [Fact]
    public async Task EstimatesGrowWithTierAndBudgetWarningsDoNotReserve()
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        var cost = rig.Services.GetRequiredService<IOptions<CostOptions>>().Value;
        cost.Budgets.PerRequestUsd = 0;
        var preview = await rig.Preview();
        Assert.Contains(preview.Warnings, w => w.Contains("per-request budget"));
        using var scope = rig.Scope();
        Assert.Empty(
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Budgets.ToListAsync()
        );
        var estimator = scope.ServiceProvider.GetRequiredService<CostEstimator>();
        var low = estimator.Estimate(
            "A",
            "docs",
            "read",
            new[] { "README.md" },
            Array.Empty<string>()
        );
        var high = estimator.Estimate(
            "B",
            "auth migration",
            "security",
            new[] { "src/Auth.cs" },
            Array.Empty<string>()
        );
        Assert.True(high.EstimatedCostMin > low.EstimatedCostMin);
        Assert.True(high.EstimatedCostMax > low.EstimatedCostMax);
    }

    [Fact]
    public async Task PureRouterNeverInvokesTriageAndRetainsProjectConstraints()
    {
        var o = Options.Create(new RoutingOptions());
        var triage = new BombTriage();
        var router = new Hrm.Infrastructure.Routing.ModelRouter(
            triage,
            new Hrm.Infrastructure.Routing.RuleBasedGuard(o),
            o
        );
        var input = new RoutingInput("security", "auth migration", new[] { "src/Auth.cs" });
        var preview = router.Preview(input);
        Assert.True(preview.Tier >= ModelTier.T3);
        Assert.Equal(0, triage.Calls);
        var limited = router.Preview(
            input with
            {
                Policy = new(new[] { "claude" }, null, ModelTier.T1),
            }
        );
        Assert.Equal(ModelTier.T1, limited.Tier);
        await router.RouteAsync(input, default);
        Assert.Equal(1, triage.Calls);
    }

    [Theory]
    [InlineData("repo")]
    [InlineData("branch")]
    [InlineData("mode")]
    [InlineData("context")]
    public async Task ConfirmationRejectsChangesToEveryExecutionInput(string field)
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        var result = await rig.Preview();
        var request = rig.Request();
        request = field switch
        {
            "repo" => request with { RepoUrl = "https://example.com/changed.git" },
            "branch" => request with { Branch = "changed" },
            "mode" => request with { Mode = "analyze" },
            _ => request with { UseContext = true },
        };
        using var scope = rig.Scope();
        var error = await Assert.ThrowsAsync<PreviewException>(() =>
            scope
                .ServiceProvider.GetRequiredService<IPlanPreviewService>()
                .ConfirmAsync(request, result.Id, default)
        );
        Assert.Equal(409, error.StatusCode);
    }

    [Fact]
    public async Task BudgetWarningsIncludeActiveReservationsWithoutChangingCounters()
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        rig.Services.GetRequiredService<IOptions<CostOptions>>().Value.Budgets.PerDayUsd = 0.9m;
        Guid id;
        using (var scope = rig.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = rig.Time.GetUtcNow().UtcDateTime;
            var b = Hrm.Domain.Cost.Budget.Create(
                rig.TenantId,
                rig.ProjectId,
                Hrm.Domain.Cost.BudgetScope.Day,
                now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                now,
                initialSpentUsd: 0.3m
            );
            id = b.Id;
            db.Budgets.Add(b);
            db.Entry(b).Property(x => x.ReservedUsd).CurrentValue = 0.5m;
            db.Entry(b).Property(x => x.ReservedUntilUtc).CurrentValue = now.AddMinutes(10);
            await db.SaveChangesAsync();
        }
        var preview = await rig.Preview();
        Assert.Contains(preview.Warnings, w => w.Contains("remaining daily budget"));
        using (var scope = rig.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var b = await db.Budgets.SingleAsync(x => x.Id == id);
            Assert.Equal(0.3m, b.SpentUsd);
            Assert.Equal(0.5m, b.ReservedUsd);
            Assert.Equal(0, b.Runs);
        }
    }

    [Fact]
    public async Task MissingCliStillReturnsConfiguredEstimateAndWarning()
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        rig.Services.GetRequiredService<ConnectAI.Cli.CliAvailabilityRegistry>()
            .Report(
                new[]
                {
                    new ConnectAI.Cli.CliProbeResult(
                        "claude",
                        "unused",
                        false,
                        null,
                        "not installed"
                    ),
                }
            );
        var result = await rig.Preview();
        Assert.NotNull(result.Packages.Single().Routing);
        Assert.Contains(result.Warnings, w => w.Contains("unavailable on the observed host"));
        Assert.Equal(0, rig.Bomb.Calls);
    }

    [Fact]
    public void RequestContentRetentionClearsThePreviewPlan()
    {
        var request = new WorkRequest(Guid.NewGuid(), "t", "d");
        request.AttachPreview(Guid.NewGuid(), "private preview text");
        request.MarkRunning();
        request.MarkCompleted("done");
        Assert.True(request.Purge(DateTime.UtcNow));
        Assert.Null(request.PreviewPlan);
        Assert.NotNull(request.PreviewId);
    }

    private sealed class BombTriage : IComplexityTriage
    {
        public int Calls;

        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<TriageResult?>(null);
        }
    }
}
