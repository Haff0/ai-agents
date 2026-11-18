using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Cost;
using Hrm.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Worker;

public sealed class CostForecastRuntimeTests
{
    [Fact]
    public async Task Disabled_job_does_not_resolve_database_or_service()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var job = Job(provider, new CostForecastOptions());

        await job.RunOnceAsync(default);
    }

    [Fact]
    public async Task Budget_exception_does_not_skip_remaining_ids_in_an_already_read_page()
    {
        var attempted = new List<Guid>();
        var fake = new FakeService
        {
            Read = (_, _, _, _) =>
                Task.FromResult(new CostThresholdBudgetPage([Id(1), Id(2)], false)),
            Evaluate = (_, budget, _) =>
            {
                attempted.Add(budget);
                return budget == Id(1)
                    ? Task.FromException<CostForecastEvaluationResult>(
                        new InvalidOperationException("injected")
                    )
                    : Task.FromResult(
                        new CostForecastEvaluationResult(
                            budget,
                            CostForecastEvaluationStatus.NoChange
                        )
                    );
            },
        };
        await using var provider = await ProviderAsync([Id(100)], fake);
        using var job = Job(
            provider,
            new CostForecastOptions { Enabled = true, MaxBudgetsPerTenantBatch = 2 }
        );

        await job.RunOnceAsync(default);

        Assert.Equal(new[] { Id(1), Id(2) }, attempted);
    }

    [Fact]
    public async Task Each_tenant_gets_one_page_per_cycle_and_the_band_resets_after_a_read_failure()
    {
        var calls = new List<(Guid Tenant, Guid? Lower)>();
        var a = Id(100);
        var b = Id(200);
        var fake = new FakeService
        {
            Read = (tenant, lower, _, _) =>
            {
                calls.Add((tenant, lower));
                return tenant == a
                    ? Task.FromException<CostThresholdBudgetPage>(
                        new InvalidOperationException("injected")
                    )
                    : Task.FromResult(new CostThresholdBudgetPage([Id(1)], true));
            },
        };
        await using var provider = await ProviderAsync([a, b], fake);
        using var job = Job(
            provider,
            new CostForecastOptions
            {
                Enabled = true,
                MaxTenantsPerCycle = 1,
                MaxBudgetsPerTenantBatch = 1,
            }
        );

        for (var i = 0; i < 3; i++)
            await job.RunOnceAsync(default);

        Assert.Equal(new[] { a, b, a }, calls.Select(c => c.Tenant));
        Assert.All(calls, call => Assert.Null(call.Lower));
    }

    [Fact]
    public async Task Cancellation_is_not_reported_as_a_completed_page()
    {
        using var cancellation = new CancellationTokenSource();
        var fake = new FakeService
        {
            Read = (_, _, _, token) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled<CostThresholdBudgetPage>(token);
            },
        };
        await using var provider = await ProviderAsync([Id(100)], fake);
        using var job = Job(provider, new CostForecastOptions { Enabled = true });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            job.RunOnceAsync(cancellation.Token)
        );
    }

    [Fact]
    public async Task Service_runs_inside_the_requested_non_system_tenant_scope()
    {
        var seen = new List<(Guid Requested, Guid? Scoped, bool System)>();
        var fake = new FakeService
        {
            Read = (_, _, _, _) => Task.FromResult(new CostThresholdBudgetPage([], false)),
        };
        await using var provider = await ProviderAsync([Id(100)], fake, seen);
        using var job = Job(provider, new CostForecastOptions { Enabled = true });

        await job.RunOnceAsync(default);

        var resolved = Assert.Single(seen);
        Assert.False(resolved.System);
        Assert.Equal(resolved.Requested, resolved.Scoped);
    }

    private static CostForecastHostedService Job(
        ServiceProvider provider,
        CostForecastOptions options
    ) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new CostForecastWorkerRuntime(
                options,
                new ThresholdTestData.Clock(),
                AllowInMemoryForTests: true
            ),
            NullLogger<CostForecastHostedService>.Instance
        );

    private static async Task<ServiceProvider> ProviderAsync(
        Guid[] tenants,
        FakeService fake,
        List<(Guid Requested, Guid? Scoped, bool System)>? seen = null
    )
    {
        var name = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddScoped<AmbientTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<AmbientTenantContext>());
        services.AddScoped<ITenantContextAccessor>(sp =>
            sp.GetRequiredService<AmbientTenantContext>()
        );
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddScoped<ICostForecastService>(sp => new ScopeCheckedService(
            fake,
            sp.GetRequiredService<ITenantContext>(),
            seen
        ));
        var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Tenants.AddRange(tenants.Select(id => Tenant.Create(id, "forecast test")));
        await db.SaveChangesAsync();
        return provider;
    }

    private static Guid Id(int value) => Guid.Parse($"{value:x8}-0000-0000-0000-000000000000");

    private sealed class FakeService : ICostForecastService
    {
        public Func<
            Guid,
            Guid?,
            int,
            CancellationToken,
            Task<CostThresholdBudgetPage>
        > Read { get; init; } =
            (_, _, _, _) => Task.FromResult(new CostThresholdBudgetPage([], false));
        public Func<
            Guid,
            Guid,
            CancellationToken,
            Task<CostForecastEvaluationResult>
        > Evaluate { get; init; } =
            (_, budget, _) =>
                Task.FromResult(
                    new CostForecastEvaluationResult(budget, CostForecastEvaluationStatus.NoChange)
                );

        public Task<CostThresholdBudgetPage> ReadBudgetPageAsync(
            Guid tenantId,
            Guid? afterBudgetId,
            int take,
            CancellationToken ct
        ) => Read(tenantId, afterBudgetId, take, ct);

        public Task<CostForecastResult> ForecastAsync(
            CostForecastRequest request,
            CancellationToken ct
        ) => throw new NotSupportedException();

        public Task<CostForecastEvaluationResult> EvaluateBudgetAsync(
            Guid tenantId,
            Guid budgetId,
            CancellationToken ct
        ) => Evaluate(tenantId, budgetId, ct);
    }

    private sealed class ScopeCheckedService(
        ICostForecastService inner,
        ITenantContext context,
        List<(Guid Requested, Guid? Scoped, bool System)>? seen
    ) : ICostForecastService
    {
        public Task<CostThresholdBudgetPage> ReadBudgetPageAsync(
            Guid tenantId,
            Guid? afterBudgetId,
            int take,
            CancellationToken ct
        )
        {
            seen?.Add((tenantId, context.TenantId, context.IsSystem));
            Assert.False(context.IsSystem);
            Assert.Equal(tenantId, context.TenantId);
            return inner.ReadBudgetPageAsync(tenantId, afterBudgetId, take, ct);
        }

        public Task<CostForecastResult> ForecastAsync(
            CostForecastRequest request,
            CancellationToken ct
        ) => inner.ForecastAsync(request, ct);

        public Task<CostForecastEvaluationResult> EvaluateBudgetAsync(
            Guid tenantId,
            Guid budgetId,
            CancellationToken ct
        )
        {
            Assert.False(context.IsSystem);
            Assert.Equal(tenantId, context.TenantId);
            return inner.EvaluateBudgetAsync(tenantId, budgetId, ct);
        }
    }
}
