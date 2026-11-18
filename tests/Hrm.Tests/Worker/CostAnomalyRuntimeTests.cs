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

public sealed class CostAnomalyRuntimeTests
{
    [Fact]
    public async Task Disabled_job_does_not_resolve_database_or_service()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var job = Job(provider, new CostAnomalyOptions());

        await job.RunOnceAsync(default);
    }

    [Fact]
    public async Task Project_exception_does_not_skip_remaining_ids_in_an_already_read_page()
    {
        var attempted = new List<Guid>();
        var fake = new FakeService
        {
            Read = (_, _, _, _) =>
                Task.FromResult(new CostThresholdBudgetPage([Id(1), Id(2)], false)),
            Evaluate = (_, project, _) =>
            {
                attempted.Add(project);
                return project == Id(1)
                    ? Task.FromException<CostAnomalyEvaluationResult>(
                        new InvalidOperationException("injected")
                    )
                    : Task.FromResult(
                        new CostAnomalyEvaluationResult(
                            project,
                            CostAnomalyEvaluationStatus.NoChange
                        )
                    );
            },
        };
        await using var provider = await ProviderAsync([Id(100)], fake);
        using var job = Job(
            provider,
            new CostAnomalyOptions { Enabled = true, MaxProjectsPerTenantBatch = 2 }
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
            new CostAnomalyOptions
            {
                Enabled = true,
                MaxTenantsPerCycle = 1,
                MaxProjectsPerTenantBatch = 1,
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
        using var job = Job(provider, new CostAnomalyOptions { Enabled = true });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            job.RunOnceAsync(cancellation.Token)
        );
    }

    [Fact]
    public async Task Invalid_enabled_options_fail_the_cycle_before_any_database_access()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var job = Job(
            provider,
            new CostAnomalyOptions { Enabled = true, Sensitivity = "Extreme" }
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() => job.RunOnceAsync(default));
    }

    private static CostAnomalyHostedService Job(
        ServiceProvider provider,
        CostAnomalyOptions options
    ) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new CostAnomalyWorkerRuntime(
                options,
                new ThresholdTestData.Clock(),
                AllowInMemoryForTests: true
            ),
            NullLogger<CostAnomalyHostedService>.Instance
        );

    private static async Task<ServiceProvider> ProviderAsync(Guid[] tenants, FakeService fake)
    {
        var name = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddScoped<AmbientTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<AmbientTenantContext>());
        services.AddScoped<ITenantContextAccessor>(sp =>
            sp.GetRequiredService<AmbientTenantContext>()
        );
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddScoped<ICostAnomalyService>(sp => new ScopeCheckedService(
            fake,
            sp.GetRequiredService<ITenantContext>()
        ));
        var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Tenants.AddRange(tenants.Select(id => Tenant.Create(id, "anomaly test")));
        await db.SaveChangesAsync();
        return provider;
    }

    private static Guid Id(int value) => Guid.Parse($"{value:x8}-0000-0000-0000-000000000000");

    private sealed class FakeService : ICostAnomalyService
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
            Task<CostAnomalyEvaluationResult>
        > Evaluate { get; init; } =
            (_, project, _) =>
                Task.FromResult(
                    new CostAnomalyEvaluationResult(project, CostAnomalyEvaluationStatus.NoChange)
                );

        public Task<CostThresholdBudgetPage> ReadProjectPageAsync(
            Guid tenantId,
            Guid? afterProjectId,
            int take,
            CancellationToken ct
        ) => Read(tenantId, afterProjectId, take, ct);

        public Task<CostAnomalyResult> DetectAsync(
            Guid tenantId,
            Guid projectId,
            DateTime nowUtc,
            CancellationToken ct
        ) => throw new NotSupportedException();

        public Task<CostAnomalyEvaluationResult> EvaluateProjectAsync(
            Guid tenantId,
            Guid projectId,
            CancellationToken ct
        ) => Evaluate(tenantId, projectId, ct);
    }

    private sealed class ScopeCheckedService(ICostAnomalyService inner, ITenantContext context)
        : ICostAnomalyService
    {
        public Task<CostThresholdBudgetPage> ReadProjectPageAsync(
            Guid tenantId,
            Guid? afterProjectId,
            int take,
            CancellationToken ct
        )
        {
            Assert.False(context.IsSystem);
            Assert.Equal(tenantId, context.TenantId);
            return inner.ReadProjectPageAsync(tenantId, afterProjectId, take, ct);
        }

        public Task<CostAnomalyResult> DetectAsync(
            Guid tenantId,
            Guid projectId,
            DateTime nowUtc,
            CancellationToken ct
        ) => inner.DetectAsync(tenantId, projectId, nowUtc, ct);

        public Task<CostAnomalyEvaluationResult> EvaluateProjectAsync(
            Guid tenantId,
            Guid projectId,
            CancellationToken ct
        )
        {
            Assert.False(context.IsSystem);
            Assert.Equal(tenantId, context.TenantId);
            return inner.EvaluateProjectAsync(tenantId, projectId, ct);
        }
    }
}
