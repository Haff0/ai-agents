using Hrm.Application;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Integration;

public sealed class DispatchCostPostgresTests
{
    [IntegrationFact(PostgresTestDatabase.Env)]
    public async Task PaidTriageIsRecordedAndBudgetedOnTheRequestsActualProject()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var project = Guid.NewGuid();
        var id = Guid.NewGuid();
        await using (var db = pg.NewContext())
        {
            db.Projects.Add(
                Project.Create(
                    project,
                    DefaultIds.TenantId,
                    "triage",
                    settingsJson: "{\"quota\":{\"monthlyBudgetUsd\":0.5}}"
                )
            );
            var work = new WorkRequest(
                id,
                DefaultIds.TenantId,
                project,
                "triage",
                "d",
                null,
                null,
                null
            );
            work.MarkRunning();
            db.WorkRequests.Add(work);
            await db.SaveChangesAsync();
        }
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = pg.ConnectionString,
                    ["Messaging:Provider"] = "InMemory",
                }
            )
            .Build();
        var services = new ServiceCollection().AddLogging();
        services.AddInfrastructure(config);
        services.AddApplication();
        services.AddSingleton<IAiCliRunner>(new Runner());
        await using var provider = services.BuildServiceProvider();
        var model = provider.GetRequiredService<ITriageModel>();
        await model.CompleteAsync(
            "private triage prompt",
            new RoutingInput(
                "t",
                "d",
                Array.Empty<string>(),
                CostContext: new RoutingCostContext(id, DefaultIds.TenantId, project)
            ),
            default
        );
        await using var verify = pg.NewContext();
        var run = await verify.AgentRuns.SingleAsync();
        Assert.Equal("$triage", run.PackageId);
        Assert.Equal(RunTriggerSources.Triage, run.TriggerSource);
        Assert.Equal("T0", run.Tier);
        Assert.Equal(0.4m, run.CostUsd);
        Assert.All(await verify.Budgets.ToListAsync(), b => Assert.Equal(project, b.ProjectId));
        var monthly = await verify.Budgets.SingleAsync(b =>
            b.Scope == Hrm.Domain.Cost.BudgetScope.Month
        );
        Assert.Equal(0.4m, monthly.SpentUsd);
        Assert.Equal(0.5m, monthly.LimitUsd);
    }

    private sealed class Runner : IAiCliRunner
    {
        public int Calls { get; private set; }

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(
                new AiCliResult(
                    0,
                    "{\"type\":\"result\",\"usage\":{\"input_tokens\":100,\"output_tokens\":20},\"total_cost_usd\":0.4}",
                    "",
                    false,
                    TimeSpan.FromMilliseconds(1),
                    false
                )
            );
        }
    }

    [IntegrationFact(PostgresTestDatabase.Env)]
    public async Task ImplementerAndReviewerArePricedBeforePlanLimitStopsTheNextCli()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = pg.ConnectionString,
                    ["Messaging:Provider"] = "InMemory",
                    ["Cost:FallbackEstimateUsd"] = "1",
                    ["Cost:Budgets:PerPlanUsd"] = "1.4",
                }
            )
            .Build();
        var runner = new Runner();
        var services = new ServiceCollection().AddLogging();
        services.AddInfrastructure(config);
        services.AddApplication();
        services.AddSingleton<IAiCliRunner>(runner);
        services.AddScoped<IDispatchCostRunner, DispatchCostRunner>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var tracked = scope.ServiceProvider.GetRequiredService<IDispatchCostRunner>();
        var id = Guid.NewGuid();
        var request = new AiCliRequest(
            "claude",
            "unpriced-test-model",
            "private test prompt",
            "/tmp",
            TimeSpan.FromSeconds(5)
        );
        await tracked.RunAsync(
            request,
            new DispatchCostContext(id, "007", "implementer", ModelTier.T1),
            default
        );
        await tracked.RunAsync(
            request,
            new DispatchCostContext(id, "007", "reviewer", ModelTier.T1),
            default
        );
        await Assert.ThrowsAsync<BudgetExceededException>(() =>
            tracked.RunAsync(
                request,
                new DispatchCostContext(id, "007", "next", ModelTier.T1),
                default
            )
        );
        Assert.Equal(2, runner.Calls);
        var report = await tracked.CompleteAsync(id, false, default);
        Assert.NotNull(report);
        Assert.Equal(0.8m, report.TotalCostUsd);
        Assert.Equal(2, report.PricedRuns);
        await using var verify = pg.NewContext();
        Assert.Equal(2, await verify.AgentRuns.CountAsync());
        Assert.Equal(2, await verify.AuditEntries.CountAsync(a => a.Action == "run.started"));
        Assert.Equal(2, await verify.AuditEntries.CountAsync(a => a.Action == "run.completed"));
        Assert.All(await verify.AgentRuns.ToListAsync(), run => Assert.Equal("007", run.PlanId));
        Assert.All(
            await verify.Budgets.ToListAsync(),
            budget => Assert.Equal(0m, budget.ReservedUsd)
        );
        Assert.Equal(WorkRequestStatus.Failed, (await verify.WorkRequests.SingleAsync()).Status);
    }
}
