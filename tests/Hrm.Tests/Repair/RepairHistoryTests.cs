using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Tests.Repair;

public sealed class RepairHistoryTests
{
    private static ServiceProvider Services()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder().Build());
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.RemoveAll<DbContextOptions>();
        var name = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task History_result_and_usage_are_persisted_without_double_counting_or_cross_tenant_access()
    {
        await using var services = Services();
        using var scope = services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(DefaultIds.TenantId, "worker");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = new WorkRequest(Guid.NewGuid(), "repair", "task");
        db.WorkRequests.Add(work);
        var parent = AgentRun.Start(work.Id, "claude", "model", "T2");
        parent.RecordUsage(2, 3, 0.02m, "cli");
        db.AgentRuns.Add(parent);
        var child = AgentRun.Start(work.Id, "claude", "stronger", "T3");
        child.RecordUsage(10, 20, 0.1m, "cli");
        child.Complete("{}");
        db.AgentRuns.Add(child);
        await db.SaveChangesAsync();
        var history = scope.ServiceProvider.GetRequiredService<IRepairHistory>();
        var request = new RepairRequest(
            work.Id,
            parent.Id,
            work.TenantId,
            work.ProjectId,
            "028",
            "PKG",
            "/unused",
            new string('a', 40),
            ["src/**"],
            "task",
            RepairLoopTests.Decision()
        );
        var failure = new ValidationFailureSummary(
            new string('a', 64),
            "safe compiler failure",
            true,
            "Code"
        );
        var id = await history.StartAsync(request, 1, request.Decision, failure, default);
        var usage = await history.UsageAsync(request, child.Id, default);
        Assert.Equal(30, usage.Tokens);
        Assert.Equal(0.1m, usage.CostUsd);
        await history.CompleteAsync(
            request,
            new(
                id,
                child.Id,
                "Passed",
                usage.Tokens,
                usage.CostUsd,
                failure.Signature,
                failure.Summary
            ),
            default
        );
        await history.SummarizeAsync(request, new(true, "Passed", 1, 100, 0.1m), default);
        var result = await new GetWorkRequestHandler(
            scope.ServiceProvider.GetRequiredService<IWorkRepository>()
        ).HandleResultAsync(work.Id, default);
        var dto = result!.Runs.Single(r => r.Id == parent.Id);
        Assert.True(dto.RepairSummary!.Passed);
        Assert.Equal(child.Id, Assert.Single(dto.RepairAttempts!).InvocationRunId);
        Assert.Equal(0.12m, await db.AgentRuns.SumAsync(r => r.CostUsd));
        Assert.Equal(
            1,
            (
                await db.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == parent.Id)
            ).RepairSummaryJson
                is null
                ? 0
                : 1
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            history.StartAsync(
                request with
                {
                    TenantId = Guid.NewGuid(),
                },
                2,
                request.Decision,
                failure,
                default
            )
        );
        using var other = services.CreateScope();
        other
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(Guid.NewGuid(), "other");
        Assert.Empty(
            await other
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .RepairAttempts.ToListAsync()
        );
        Assert.Null(
            await new GetWorkRequestHandler(
                other.ServiceProvider.GetRequiredService<IWorkRepository>()
            ).HandleResultAsync(work.Id, default)
        );
    }

    [Fact]
    public void Repair_attempt_cannot_be_completed_twice_and_purge_keeps_usage_metadata()
    {
        var attempt = RepairAttempt.Start(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            "claude",
            "model",
            "T2",
            new string('a', 64),
            "private summary"
        );
        attempt.Complete(Guid.NewGuid(), "Passed", 10, 0.1m, new string('b', 64), "diagnostic");
        Assert.Throws<InvalidOperationException>(() =>
            attempt.Complete(null, "Failed", 0, 0, new string('b', 64), "x")
        );
        attempt.PurgeSummary();
        Assert.Null(attempt.Summary);
        Assert.Equal(10, attempt.Tokens);
        Assert.Equal("Passed", attempt.Outcome);
    }

    [Fact]
    public void Repair_table_has_tenant_filter_composite_parent_key_and_RLS_coverage()
    {
        using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql("Host=unused;Database=unused")
                .Options
        );
        var model = db.Model.FindEntityType(typeof(RepairAttempt))!;
        Assert.NotNull(model.GetQueryFilter());
        Assert.Contains(
            model.GetForeignKeys(),
            fk =>
                fk.Properties.Select(p => p.Name).SequenceEqual(new[] { "TenantId", "ParentRunId" })
        );
        Assert.Contains(
            model.GetIndexes(),
            i =>
                i.IsUnique
                && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ParentRunId", "Index" })
        );
        Assert.Contains(RowLevelSecuritySql.Tables, t => t.Table == "RepairAttempts");
        Assert.Contains(
            "ALTER TABLE \"RepairAttempts\" FORCE ROW LEVEL SECURITY",
            RowLevelSecuritySql.EnableScript()
        );
    }
}
