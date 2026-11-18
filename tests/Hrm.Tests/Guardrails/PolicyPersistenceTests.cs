using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Guardrails;

public sealed class PolicyPersistenceTests
{
    [Fact]
    public async Task DispatchPolicyUpdatesOnlyTheExactRunInTheCallersTenant()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var tenant = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var first = AgentRun.Start(Guid.NewGuid(), "fake", "model", "T2", tenantId: tenant);
        first.Complete("{}");
        var second = AgentRun.Start(Guid.NewGuid(), "fake", "model", "T2", tenantId: tenant);
        second.Complete("{}");
        var other = AgentRun.Start(Guid.NewGuid(), "fake", "model", "T2", tenantId: foreign);
        other.Complete("{}");
        await using (var seed = new AppDbContext(options))
        {
            seed.AgentRuns.AddRange(first, second, other);
            await seed.SaveChangesAsync();
        }
        var services = new ServiceCollection();
        services.AddScoped<ITenantContextAccessor, AmbientTenantContext>();
        services.AddScoped(sp => new AppDbContext(
            options,
            sp.GetRequiredService<ITenantContextAccessor>()
        ));
        using var provider = services.BuildServiceProvider();
        var caller = new AmbientTenantContext();
        caller.SetTenant(tenant);
        var runner = new DispatchCostRunner(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new UnusedRunner(),
            Options.Create(new CostOptions()),
            caller
        );
        const string metadata =
            """[{"Rule":"ProtectedPath","Path":".github/ci.yml","Detail":"review required"}]""";
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RecordPolicyViolationAsync(first.WorkRequestId, second.Id, metadata, default)
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RecordPolicyViolationAsync(other.WorkRequestId, other.Id, metadata, default)
        );
        await runner.RecordPolicyViolationAsync(first.WorkRequestId, first.Id, metadata, default);
        await using var verify = new AppDbContext(options);
        Assert.Equal(
            AgentRunStatus.Failed,
            (await verify.AgentRuns.SingleAsync(r => r.Id == first.Id)).Status
        );
        Assert.Equal(
            AgentRunStatus.Completed,
            (await verify.AgentRuns.SingleAsync(r => r.Id == second.Id)).Status
        );
        Assert.Equal(
            AgentRunStatus.Completed,
            (await verify.AgentRuns.SingleAsync(r => r.Id == other.Id)).Status
        );
    }

    private sealed class UnusedRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            throw new InvalidOperationException("No CLI invocation expected.");
    }

    [Fact]
    public async Task PolicyMetadataPersistsAndRetentionClearsItWithoutLosingUsage()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var id = Guid.NewGuid();
        await using (var db = new AppDbContext(options))
        {
            var run = AgentRun.Start(id, "fake", "model", "T2");
            run.Complete("{}");
            run.RecordUsage(10, 20, 0.2m, "cli");
            run.RejectByPolicy(
                """[{"Rule":"ProtectedPath","Path":".github/ci.yml","Detail":"review required"}]"""
            );
            db.AgentRuns.Add(run);
            await db.SaveChangesAsync();
        }
        await using (var db = new AppDbContext(options))
        {
            var run = await db.AgentRuns.SingleAsync();
            Assert.Equal(AgentRunStatus.Failed, run.Status);
            Assert.Contains("ProtectedPath", run.PolicyViolationsJson);
            Assert.True(run.PurgeContent(DateTime.UtcNow));
            Assert.Null(run.PolicyViolationsJson);
            Assert.Equal(0.2m, run.CostUsd);
            await db.SaveChangesAsync();
        }
        await using var verify = new AppDbContext(options);
        Assert.Null((await verify.AgentRuns.SingleAsync()).PolicyViolationsJson);
    }
}
