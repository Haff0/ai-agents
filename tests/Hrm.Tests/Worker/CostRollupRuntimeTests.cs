using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Cost;
using Hrm.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Worker;

public sealed class CostRollupRuntimeTests
{
    [Fact]
    public async Task Disabled_job_does_not_resolve_database_or_builder()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var job = new CostRollupHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new CostRollupOptions()),
            new CostRollupTestData.Clock(),
            NullLogger<CostRollupHostedService>.Instance
        );
        await job.RunOnceAsync(default);
    }

    [Fact]
    public async Task Job_rotates_beyond_first_tenant_and_advances_history_only_after_tenant_sweep()
    {
        var calls = new List<(Guid Tenant, DateTime Day)>();
        var cleanup = new List<Guid>();
        var name = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddScoped<AmbientTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<AmbientTenantContext>());
        services.AddScoped<ITenantContextAccessor>(sp =>
            sp.GetRequiredService<AmbientTenantContext>()
        );
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddScoped<ICostRollupBuilder>(sp => new FakeBuilder
        {
            OnDay = (tenant, day, _) =>
            {
                var context = sp.GetRequiredService<ITenantContext>();
                Assert.False(context.IsSystem);
                Assert.Equal(tenant, context.TenantId);
                calls.Add((tenant, day));
                return Task.FromResult(new CostRollupDayResult(day, CostRollupDayStatus.Completed));
            },
            OnCleanup = (tenant, _) =>
            {
                cleanup.Add(tenant);
                return Task.FromResult(0);
            },
        });
        using var provider = services.BuildServiceProvider();
        var tenants = new[] { Guid.NewGuid(), Guid.NewGuid() };
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Tenants.AddRange(tenants.Select(id => Tenant.Create(id, "test")));
            await db.SaveChangesAsync();
        }
        using var job = new CostRollupHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new CostRollupOptions { Enabled = true, MaxTenantsPerCycle = 1 }),
            new CostRollupTestData.Clock(),
            NullLogger<CostRollupHostedService>.Instance
        );
        for (var i = 0; i < 4; i++)
            await job.RunOnceAsync(default);
        Assert.Equal(12, calls.Count);
        foreach (var tenant in tenants)
        {
            var days = calls.Where(x => x.Tenant == tenant).Select(x => x.Day).ToArray();
            Assert.Equal(2, days.Count(day => day == CostRollupTestData.Day));
            Assert.Equal(2, days.Count(day => day == CostRollupTestData.Day.AddDays(-1)));
            Assert.Contains(CostRollupTestData.Day.AddDays(-180), days);
            Assert.Contains(CostRollupTestData.Day.AddDays(-179), days);
            Assert.Equal(2, cleanup.Count(id => id == tenant));
        }
    }

    [Fact]
    public void Every_costs_command_is_routed_before_normal_host_and_parser_requires_exact_subcommand()
    {
        Assert.False(CostRollupCommand.IsRequested([]));
        Assert.False(CostRollupCommand.IsRequested(["worker"]));
        Assert.True(CostRollupCommand.IsRequested(["costs"]));
        Assert.True(CostRollupCommand.IsRequested(["COSTS", "rebuld"]));
        Assert.False(CostRollupCommand.TryParse(["costs"], out _));
        Assert.False(CostRollupCommand.TryParse(["costs", "rebuld"], out _));
        var args = ValidArguments();
        Assert.True(CostRollupCommand.TryParse(args, out var request));
        Assert.Equal(DateTimeKind.Utc, request!.FromUtc.Kind);
        Assert.Equal(CostRollupTestData.Day, request.FromUtc);
        args[1] = "rebuld";
        Assert.False(CostRollupCommand.TryParse(args, out _));
    }

    [Fact]
    public void Parser_rejects_duplicate_unknown_extra_invalid_and_overlong_ranges()
    {
        var valid = ValidArguments();
        var duplicate = valid.ToArray();
        duplicate[6] = "--from";
        Assert.False(CostRollupCommand.TryParse(duplicate, out _));
        var unknown = valid.ToArray();
        unknown[6] = "--database";
        Assert.False(CostRollupCommand.TryParse(unknown, out _));
        Assert.False(CostRollupCommand.TryParse([.. valid, "--extra", "x"], out _));
        var invalidTenant = valid.ToArray();
        invalidTenant[3] = Guid.Empty.ToString();
        Assert.False(CostRollupCommand.TryParse(invalidTenant, out _));
        var invalidDate = valid.ToArray();
        invalidDate[5] = "2026-10-30T00:00:00Z";
        Assert.False(CostRollupCommand.TryParse(invalidDate, out _));
        var tooLong = valid.ToArray();
        tooLong[5] = "2026-09-01";
        Assert.False(CostRollupCommand.TryParse(tooLong, out _));
        var reversed = valid.ToArray();
        reversed[5] = "2026-11-02";
        Assert.False(CostRollupCommand.TryParse(reversed, out _));
    }

    [Theory]
    [InlineData(CostRollupDayStatus.Completed, 0)]
    [InlineData(CostRollupDayStatus.Busy, 2)]
    [InlineData(CostRollupDayStatus.Failed, 2)]
    public async Task Cli_reports_incomplete_status_with_nonzero_exit_without_opening_ambient_database(
        CostRollupDayStatus status,
        int expected
    )
    {
        var request = new CostRollupRebuildRequest(
            Guid.NewGuid(),
            CostRollupTestData.Day,
            CostRollupTestData.Day.AddDays(1)
        );
        var fake = new FakeBuilder
        {
            OnRange = (tenant, from, to, _) =>
                Task.FromResult(new CostRollupRangeResult(tenant, from, to, [new(from, status)])),
        };
        using var output = new StringWriter();
        Assert.Equal(
            expected,
            await CostRollupCommand.ExecuteAsync(request, fake, output, default)
        );
        Assert.Contains(
            $"allSucceeded={status == CostRollupDayStatus.Completed}",
            output.ToString()
        );
    }

    [Fact]
    public async Task Cli_missing_coverage_and_wrong_tenant_are_not_success()
    {
        var request = new CostRollupRebuildRequest(
            Guid.NewGuid(),
            CostRollupTestData.Day,
            CostRollupTestData.Day.AddDays(2)
        );
        var fake = new FakeBuilder
        {
            OnRange = (tenant, from, to, _) =>
                Task.FromResult(
                    new CostRollupRangeResult(
                        tenant,
                        from,
                        to,
                        [new(from, CostRollupDayStatus.Completed)]
                    )
                ),
        };
        using var output = new StringWriter();
        Assert.Equal(2, await CostRollupCommand.ExecuteAsync(request, fake, output, default));
        fake.OnRange = (_, from, to, _) =>
            Task.FromResult(new CostRollupRangeResult(Guid.NewGuid(), from, to, []));
        Assert.Equal(2, await CostRollupCommand.ExecuteAsync(request, fake, output, default));
    }

    [Fact]
    public async Task Cli_cancellation_returns_130_and_never_prints_all_success()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var request = new CostRollupRebuildRequest(
            Guid.NewGuid(),
            CostRollupTestData.Day,
            CostRollupTestData.Day.AddDays(1)
        );
        var fake = new FakeBuilder
        {
            OnRange = (_, _, _, token) => Task.FromCanceled<CostRollupRangeResult>(token),
        };
        using var output = new StringWriter();
        Assert.Equal(
            130,
            await CostRollupCommand.ExecuteAsync(request, fake, output, cancellation.Token)
        );
        Assert.Contains("completed days may remain committed", output.ToString());
        Assert.DoesNotContain("allSucceeded=True", output.ToString());
    }

    private static string[] ValidArguments() =>
        [
            "costs",
            "rebuild",
            "--tenant",
            Guid.NewGuid().ToString(),
            "--from",
            "2026-10-30",
            "--to",
            "2026-10-31",
        ];

    private sealed class FakeBuilder : ICostRollupBuilder
    {
        internal Func<
            Guid,
            DateTime,
            DateTime,
            CancellationToken,
            Task<CostRollupRangeResult>
        >? OnRange { get; set; }
        internal Func<
            Guid,
            DateTime,
            CancellationToken,
            Task<CostRollupDayResult>
        >? OnDay { get; init; }
        internal Func<Guid, CancellationToken, Task<int>>? OnCleanup { get; init; }

        public Task<CostRollupRangeResult> RebuildRangeAsync(
            Guid tenantId,
            DateTime fromUtc,
            DateTime toUtc,
            CancellationToken ct
        ) => OnRange!(tenantId, fromUtc, toUtc, ct);

        public Task<CostRollupDayResult> RebuildDayAsync(
            Guid tenantId,
            DateTime dayUtc,
            CancellationToken ct
        ) => OnDay!(tenantId, dayUtc, ct);

        public Task<int> CleanupAsync(Guid tenantId, CancellationToken ct) =>
            OnCleanup!(tenantId, ct);
    }
}
