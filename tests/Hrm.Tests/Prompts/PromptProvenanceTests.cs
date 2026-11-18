using System.Net;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Prompts;

public sealed class PromptProvenanceTests
{
    [Fact]
    public void ProvenanceIsImmutableAndSurvivesContentPurge()
    {
        var run = AgentRun.Start(Guid.NewGuid(), "cli", "model", "T2");
        run.RecordPromptTemplate("executor/run", 2);
        Assert.Throws<InvalidOperationException>(() => run.RecordPromptTemplate("executor/run", 3));
        run.Fail("failure");
        run.PurgeContent(DateTime.UtcNow);
        Assert.Equal(("executor/run", 2), (run.PromptTemplateId, run.PromptTemplateVersion));
        Assert.Null(run.ErrorMessage);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("executor/run", null)]
    [InlineData("", 1)]
    [InlineData("executor/run", 0)]
    public void PartialOrInvalidProvenanceIsRejected(string? id, int? version) =>
        Assert.Throws<ArgumentException>(() =>
            AgentRun.Start(Guid.NewGuid(), "cli", "model", "T2").RecordPromptTemplate(id, version)
        );

    [Theory]
    [InlineData("PKG-1", "implementer/package", false)]
    [InlineData("PKG-1:review", "reviewer/review", true)]
    [InlineData("$triage", "triage/classify", false)]
    public async Task CostLedgerPersistsExactInvocationVersionIncludingTimeouts(
        string package,
        string template,
        bool timeout
    )
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection().AddLogging();
        services.AddInfrastructure(config);
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.RemoveAll<DbContextOptions>();
        var database = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(database));
        services.AddScoped<IBudgetGuard, AllowBudget>();
        services.AddSingleton<IAiCliRunner>(new Runner(timeout));
        await using var provider = services.BuildServiceProvider();
        var work = Guid.NewGuid();
        var request = new AiCliRequest(
            "claude",
            "model",
            "prompt",
            System.IO.Path.GetTempPath(),
            TimeSpan.FromMinutes(1)
        )
        {
            PromptTemplateId = template,
            PromptTemplateVersion = 2,
        };
        var result = await provider
            .GetRequiredService<IDispatchCostRunner>()
            .RunAsync(
                request,
                new DispatchCostContext(work, "024", package, ModelTier.T2),
                default
            );
        using var scope = provider.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(Hrm.Domain.Tenancy.DefaultIds.TenantId, "verify");
        var stored = await scope
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .AgentRuns.SingleAsync();
        Assert.Equal(result.AgentRunId, stored.Id);
        Assert.Equal((template, 2), (stored.PromptTemplateId, stored.PromptTemplateVersion));
        Assert.Equal(timeout ? AgentRunStatus.Failed : AgentRunStatus.Completed, stored.Status);
    }

    [Fact]
    public async Task HttpResultAndDetailExposeMetadataAndKeepLegacyNulls()
    {
        await using var factory = new TenancyApiFactory();
        var client = new TenancyClient(factory);
        var project = await client.CreateProjectAsync(Alice, "Prompt test");
        var work = await client.CreateWorkRequestAsync(Alice, project);
        using (var scope = factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(TenantA, "worker");
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var run = AgentRun.Start(work, "cli", "model", "T2", tenantId: TenantA);
            run.RecordPromptTemplate("executor/run", 2);
            run.Fail("timeout");
            db.AgentRuns.Add(run);
            db.AgentRuns.Add(AgentRun.Start(work, "legacy", "old", "T2", tenantId: TenantA));
            await db.SaveChangesAsync();
        }
        foreach (var suffix in new[] { "", "/result" })
        {
            var response = await client.GetAsync(Alice, $"/api/work-requests/{work}{suffix}");
            Assert.Equal(HttpStatusCode.OK, response.Status);
            var runs = response.Body.GetProperty("runs").EnumerateArray().ToArray();
            var current = runs.Single(r => r.GetProperty("cli").GetString() == "cli");
            Assert.Equal("executor/run", current.GetProperty("promptTemplateId").GetString());
            Assert.Equal(2, current.GetProperty("promptTemplateVersion").GetInt32());
            Assert.Equal(
                System.Text.Json.JsonValueKind.Null,
                runs.Single(r => r.GetProperty("cli").GetString() == "legacy")
                    .GetProperty("promptTemplateVersion")
                    .ValueKind
            );
        }
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(Mallory, $"/api/work-requests/{work}/result")).Status
        );
    }

    private sealed class AllowBudget : IBudgetGuard
    {
        public Task<BudgetDecision> ReserveAsync(BudgetRunContext context, CancellationToken ct) =>
            Task.FromResult(BudgetDecision.AllowedWithoutBudget);

        public Task SettleAsync(
            BudgetReservation reservation,
            RunCostOutcome? outcome,
            CancellationToken ct
        ) => Task.CompletedTask;
    }

    private sealed class Runner(bool timeout) : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            Task.FromResult(
                new AiCliResult(timeout ? -1 : 0, "", "", timeout, TimeSpan.Zero, false)
            );
    }
}
