using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Cost;

/// <summary>InMemory explicit chỉ kiểm chứng luồng dữ liệu; không thay proof transaction/lock/RLS PostgreSQL.</summary>
public sealed class CostRollupPersistenceTests
{
    [Fact]
    public async Task InMemory_requires_explicit_test_permission_and_matching_non_system_tenant()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = NewDb(tenant);
        var production = NewBuilder(db, tenant, allowInMemory: false);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            production.RebuildDayAsync(id, CostRollupTestData.Day, default)
        );
        var test = NewBuilder(db, tenant);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            test.RebuildDayAsync(Guid.NewGuid(), CostRollupTestData.Day, default)
        );
        tenant.SetSystem();
        await Assert.ThrowsAsync<InvalidOperationException>(() => test.CleanupAsync(id, default));
        tenant.SetTenant(id);
        Assert.Equal(
            CostRollupDayStatus.Completed,
            (await test.RebuildDayAsync(id, CostRollupTestData.Day, default)).Status
        );
    }

    [Fact]
    public async Task Replay_late_usage_and_empty_day_replace_both_grains_without_inventing_unknowns()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = NewDb(tenant);
        var runs = await CostRollupTestData.SeedAsync(db, id, Guid.NewGuid(), null, 2m);
        var builder = NewBuilder(db, tenant);
        var first = await builder.RebuildDayAsync(id, CostRollupTestData.Day, default);
        Assert.Equal(CostRollupDayStatus.Completed, first.Status);
        Assert.Equal(2m, first.KnownCostUsd);
        Assert.Equal(2, first.RowsWritten);
        var daily = await db.CostRollups.SingleAsync(x =>
            x.Granularity == CostRollupGranularities.Day
        );
        Assert.Equal(2, daily.Runs);
        Assert.Equal(1, daily.PricedRuns);
        Assert.Null(daily.InputTokens);
        Assert.Equal(0, daily.InputTokenRuns);
        Assert.Null(daily.RetryRuns);
        Assert.Equal(0, daily.RetryClassifiedRuns);
        var late = await db.AgentRuns.SingleAsync(x => x.Id == runs[0]);
        late.RecordUsage(9, 0, 5m, "cli");
        await db.SaveChangesAsync();
        Assert.Equal(
            7m,
            (await builder.RebuildDayAsync(id, CostRollupTestData.Day, default)).KnownCostUsd
        );
        Assert.Equal(
            7m,
            (await builder.RebuildDayAsync(id, CostRollupTestData.Day, default)).KnownCostUsd
        );
        Assert.Equal(2, await db.CostRollups.CountAsync());
        daily = await db.CostRollups.SingleAsync(x => x.Granularity == CostRollupGranularities.Day);
        Assert.Equal(9L, daily.InputTokens);
        Assert.Equal(1, daily.InputTokenRuns);
        Assert.Equal(0L, daily.OutputTokens);
        db.AgentRuns.RemoveRange(await db.AgentRuns.ToListAsync());
        await db.SaveChangesAsync();
        Assert.Equal(
            0,
            (await builder.RebuildDayAsync(id, CostRollupTestData.Day, default)).RowsWritten
        );
        Assert.Empty(await db.CostRollups.ToListAsync());
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Bounded_source_overflow_keeps_previous_rollup_and_does_not_publish_partial_day()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        var project = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = NewDb(tenant);
        await CostRollupTestData.SeedAsync(db, id, project, 3m);
        var builder = NewBuilder(db, tenant, new() { MaxRunsPerDay = 1 });
        Assert.Equal(
            CostRollupDayStatus.Completed,
            (await builder.RebuildDayAsync(id, CostRollupTestData.Day, default)).Status
        );
        await CostRollupTestData.SeedAsync(db, id, project, 4m);
        var failed = await builder.RebuildDayAsync(id, CostRollupTestData.Day, default);
        Assert.Equal(CostRollupDayStatus.Failed, failed.Status);
        Assert.Equal("cost_rollup.source_limit", failed.ErrorCode);
        Assert.Equal(
            3m,
            (
                await db.CostRollups.SingleAsync(x => x.Granularity == CostRollupGranularities.Day)
            ).CostUsd
        );
    }

    [Fact]
    public async Task Checked_token_overflow_keeps_previous_rows()
    {
        var tenant = new AmbientTenantContext();
        var id = Guid.NewGuid();
        tenant.SetTenant(id);
        await using var db = NewDb(tenant);
        var runs = await CostRollupTestData.SeedAsync(db, id, Guid.NewGuid(), 1m, 2m);
        var builder = NewBuilder(db, tenant);
        await builder.RebuildDayAsync(id, CostRollupTestData.Day, default);
        foreach (var run in await db.AgentRuns.ToListAsync())
            run.RecordUsage(run.Id == runs[0] ? long.MaxValue : 1, null, run.CostUsd, "cli");
        await db.SaveChangesAsync();
        var result = await builder.RebuildDayAsync(id, CostRollupTestData.Day, default);
        Assert.Equal("cost_rollup.aggregate_overflow", result.ErrorCode);
        Assert.Equal(
            3m,
            (
                await db.CostRollups.SingleAsync(x => x.Granularity == CostRollupGranularities.Day)
            ).CostUsd
        );
    }

    [Fact]
    public async Task Both_join_sides_are_tenant_bound_and_cleanup_preserves_other_tenant_and_cutoff()
    {
        var tenant = new AmbientTenantContext();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var projectA = Guid.NewGuid();
        var projectB = Guid.NewGuid();
        tenant.SetSystem();
        await using var db = NewDb(tenant);
        await CostRollupTestData.SeedAsync(db, a, projectA, 1m);
        await CostRollupTestData.SeedAsync(db, b, projectB, 50m);
        var foreignWork = await db.WorkRequests.SingleAsync(x => x.TenantId == b);
        var corrupt = AgentRun.Start(foreignWork.Id, "cli", "m", "T2", tenantId: a);
        corrupt.RecordUsage(null, null, 100m, "cli");
        db.AgentRuns.Add(corrupt);
        db.Entry(corrupt).Property(x => x.StartedUtc).CurrentValue =
            CostRollupTestData.Day.AddHours(2);
        var cutoff = CostRollupTestData.Day.AddDays(-180);
        db.CostRollups.AddRange(
            CostRollupTestData.Row(a, projectA, cutoff.AddDays(-1)),
            CostRollupTestData.Row(a, projectA, cutoff),
            CostRollupTestData.Row(b, projectB, cutoff.AddDays(-1))
        );
        await db.SaveChangesAsync();
        tenant.SetTenant(a);
        var builder = NewBuilder(db, tenant);
        Assert.Equal(
            1m,
            (await builder.RebuildDayAsync(a, CostRollupTestData.Day, default)).KnownCostUsd
        );
        Assert.Equal(1, await builder.CleanupAsync(a, default));
        Assert.Single(await db.CostRollups.Where(x => x.BucketStartUtc == cutoff).ToListAsync());
        Assert.Equal(1, await db.CostRollups.IgnoreQueryFilters().CountAsync(x => x.TenantId == b));
        Assert.Equal(3, await db.AgentRuns.IgnoreQueryFilters().CountAsync());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            builder.RebuildDayAsync(a, cutoff.AddDays(-1), default)
        );
        Assert.Equal(1, await db.CostRollups.IgnoreQueryFilters().CountAsync(x => x.TenantId == b));
    }

    [Fact]
    public void Mapping_uses_full_dimension_key_precision_and_tenant_filter()
    {
        var tenant = new AmbientTenantContext();
        using var db = NewDb(tenant);
        var entity = db.Model.FindEntityType(typeof(CostRollup))!;
        Assert.Equal(8, entity.FindPrimaryKey()!.Properties.Count);
        Assert.Equal(28, entity.FindProperty(nameof(CostRollup.CostUsd))!.GetPrecision());
        Assert.Equal(6, entity.FindProperty(nameof(CostRollup.CostUsd))!.GetScale());
        Assert.NotNull(entity.GetQueryFilter());
    }

    private static AppDbContext NewDb(ITenantContext tenant) =>
        new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options,
            tenant
        );

    private static RollupBuilder NewBuilder(
        AppDbContext db,
        ITenantContext tenant,
        CostRollupOptions? options = null,
        bool allowInMemory = true
    ) =>
        new(
            db,
            tenant,
            Options.Create(options ?? new()),
            Options.Create(new RetentionOptions()),
            new CostRollupTestData.Clock(),
            allowInMemory
        );
}

internal static class CostRollupTestData
{
    internal static readonly DateTime Day = new(2026, 10, 30, 0, 0, 0, DateTimeKind.Utc);

    internal sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Day.AddHours(12));
    }

    internal static CostRollup Row(Guid tenant, Guid project, DateTime day) =>
        CostRollup.Create(
            new(
                tenant,
                project,
                day,
                CostRollupGranularities.Day,
                RunTriggerSources.Unknown,
                "m",
                "T2",
                "cli"
            ),
            1,
            1,
            1m,
            0,
            null,
            0,
            null
        );

    internal static async Task<Guid[]> SeedAsync(
        AppDbContext db,
        Guid tenant,
        Guid project,
        params decimal?[] costs
    )
    {
        if (!await db.Tenants.AnyAsync(x => x.Id == tenant))
            db.Tenants.Add(Tenant.Create(tenant, "cost test"));
        if (!await db.Projects.IgnoreQueryFilters().AnyAsync(x => x.Id == project))
            db.Projects.Add(Project.Create(project, tenant, "cost test"));
        var work = new WorkRequest(
            Guid.NewGuid(),
            tenant,
            project,
            "cost test",
            "d",
            null,
            null,
            null
        );
        db.WorkRequests.Add(work);
        var runs = costs
            .Select(cost =>
            {
                var run = AgentRun.Start(work.Id, "cli", "m", "T2", tenantId: tenant);
                run.RecordUsage(null, null, cost, "cli");
                db.AgentRuns.Add(run);
                db.Entry(run).Property(x => x.StartedUtc).CurrentValue = Day.AddHours(2);
                return run.Id;
            })
            .ToArray();
        await db.SaveChangesAsync();
        return runs;
    }
}
