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

public sealed class CostThresholdRuntimeTests
{
    [Fact]
    public async Task Disabled_job_does_not_resolve_database_or_evaluator()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var job = Job(provider, new CostThresholdOptions());
        await job.RunOnceAsync(default);
    }

    [Fact]
    public async Task Shared_band_visits_small_tenant_each_sweep_and_uses_min_boundary_before_rescanning_late_updates()
    {
        var a = Id(100);
        var b = Id(200);
        var scenario = new SharedBandScenario(a, b);
        var fake = scenario.CreateEvaluator();
        await using var provider = await ProviderAsync([a, b], fake);
        using var job = Job(
            provider,
            new CostThresholdOptions
            {
                Enabled = true,
                MaxTenantsPerCycle = 1,
                MaxBudgetsPerTenantBatch = 1,
            }
        );
        for (var i = 0; i < 9; i++)
            await job.RunOnceAsync(default);
        Assert.Equal(new[] { a, b, a, b, a, b, a, b, a }, scenario.Pages.Select(p => p.Tenant));
        Assert.Equal(
            new Guid?[] { null, null, Id(5), Id(5), Id(10), Id(10), Id(20), Id(20), null },
            scenario.Pages.Select(p => p.Lower)
        );
        Assert.Equal(
            new[] { Id(10), Id(5), Id(10), Id(25), Id(20), Id(25), Id(30), Id(25), Id(10) },
            scenario.Attempted
        );
    }

    [Fact]
    public async Task Budget_exception_does_not_skip_remaining_ids_in_an_already_read_page()
    {
        var attempted = new List<Guid>();
        var tenant = Id(100);
        var fake = new FakeEvaluator
        {
            Read = (_, _, _, _) =>
                Task.FromResult(new CostThresholdBudgetPage([Id(1), Id(2)], false)),
            Evaluate = (_, budget, _) =>
            {
                attempted.Add(budget);
                return budget == Id(1)
                    ? Task.FromException<CostThresholdEvaluationResult>(
                        new InvalidOperationException("injected")
                    )
                    : Task.FromResult(
                        new CostThresholdEvaluationResult(
                            budget,
                            CostThresholdEvaluationStatus.NoChange
                        )
                    );
            },
        };
        await using var provider = await ProviderAsync([tenant], fake);
        using var job = Job(
            provider,
            new CostThresholdOptions { Enabled = true, MaxBudgetsPerTenantBatch = 2 }
        );
        await job.RunOnceAsync(default);
        Assert.Equal(new[] { Id(1), Id(2) }, attempted);
    }

    [Fact]
    public async Task Read_page_failure_still_visits_other_tenant_and_resets_band_instead_of_skipping_unknown_ids()
    {
        var calls = new List<(Guid Tenant, Guid? Lower)>();
        var a = Id(100);
        var b = Id(200);
        var fake = FailingPageEvaluator(calls, a);
        await using var provider = await ProviderAsync([a, b], fake);
        using var job = Job(
            provider,
            new CostThresholdOptions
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
        var fake = new FakeEvaluator
        {
            Read = (_, _, _, token) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled<CostThresholdBudgetPage>(token);
            },
        };
        await using var provider = await ProviderAsync([Id(100)], fake);
        using var job = Job(provider, new CostThresholdOptions { Enabled = true });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            job.RunOnceAsync(cancellation.Token)
        );
    }

    private static CostThresholdHostedService Job(
        ServiceProvider provider,
        CostThresholdOptions options
    ) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new CostThresholdWorkerRuntime(
                options,
                new ThresholdTestData.Clock(),
                AllowInMemoryForTests: true
            ),
            NullLogger<CostThresholdHostedService>.Instance
        );

    private static async Task<ServiceProvider> ProviderAsync(Guid[] tenants, FakeEvaluator fake)
    {
        var name = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddScoped<AmbientTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<AmbientTenantContext>());
        services.AddScoped<ITenantContextAccessor>(sp =>
            sp.GetRequiredService<AmbientTenantContext>()
        );
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddScoped<ICostThresholdEvaluator>(sp => new ScopeCheckedEvaluator(
            fake,
            sp.GetRequiredService<ITenantContext>()
        ));
        var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Tenants.AddRange(tenants.Select(id => Tenant.Create(id, "threshold test")));
        await db.SaveChangesAsync();
        return provider;
    }

    private static Guid Id(int value) => Guid.Parse($"{value:x8}-0000-0000-0000-000000000000");

    private sealed class FakeEvaluator : ICostThresholdEvaluator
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
            Task<CostThresholdEvaluationResult>
        > Evaluate { get; init; } =
            (_, budget, _) =>
                Task.FromResult(
                    new CostThresholdEvaluationResult(
                        budget,
                        CostThresholdEvaluationStatus.NoChange
                    )
                );

        public Task<CostThresholdBudgetPage> ReadBudgetPageAsync(
            Guid tenantId,
            Guid? lowerBudgetId,
            int pageSize,
            CancellationToken ct
        ) => Read(tenantId, lowerBudgetId, pageSize, ct);

        public Task<CostThresholdEvaluationResult> EvaluateBudgetAsync(
            Guid tenantId,
            Guid budgetId,
            CancellationToken ct
        ) => Evaluate(tenantId, budgetId, ct);
    }

    private sealed class ScopeCheckedEvaluator(
        ICostThresholdEvaluator inner,
        ITenantContext context
    ) : ICostThresholdEvaluator
    {
        public Task<CostThresholdBudgetPage> ReadBudgetPageAsync(
            Guid tenantId,
            Guid? lowerBudgetId,
            int pageSize,
            CancellationToken ct
        )
        {
            Assert.False(context.IsSystem);
            Assert.Equal(tenantId, context.TenantId);
            return inner.ReadBudgetPageAsync(tenantId, lowerBudgetId, pageSize, ct);
        }

        public Task<CostThresholdEvaluationResult> EvaluateBudgetAsync(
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

    private sealed class SharedBandScenario(Guid a, Guid b)
    {
        private readonly Dictionary<Guid, Guid[]> _budgets = new()
        {
            [a] = [Id(10), Id(20), Id(30)],
            [b] = [Id(5), Id(25)],
        };
        public List<(Guid Tenant, Guid? Lower)> Pages { get; } = [];
        public List<Guid> Attempted { get; } = [];

        public FakeEvaluator CreateEvaluator() =>
            new() { Read = ReadAsync, Evaluate = EvaluateAsync };

        private Task<CostThresholdBudgetPage> ReadAsync(
            Guid tenant,
            Guid? lower,
            int count,
            CancellationToken ct
        )
        {
            Pages.Add((tenant, lower));
            var eligible = _budgets[tenant]
                .Where(id => lower is null || CostThresholdGuidOrder.Compare(id, lower.Value) > 0)
                .ToArray();
            return Task.FromResult(
                new CostThresholdBudgetPage(eligible.Take(count).ToArray(), eligible.Length > count)
            );
        }

        private Task<CostThresholdEvaluationResult> EvaluateAsync(
            Guid tenant,
            Guid budget,
            CancellationToken ct
        )
        {
            Attempted.Add(budget);
            return Task.FromResult(
                new CostThresholdEvaluationResult(budget, CostThresholdEvaluationStatus.NoChange)
            );
        }
    }

    private static FakeEvaluator FailingPageEvaluator(
        List<(Guid Tenant, Guid? Lower)> calls,
        Guid a
    )
    {
        var failOnce = true;
        return new FakeEvaluator
        {
            Read = (tenant, lower, _, _) =>
            {
                calls.Add((tenant, lower));
                if (tenant == a && failOnce)
                {
                    failOnce = false;
                    return Task.FromException<CostThresholdBudgetPage>(
                        new InvalidOperationException("injected")
                    );
                }
                return Task.FromResult(new CostThresholdBudgetPage([Id(10)], true));
            },
        };
    }
}
