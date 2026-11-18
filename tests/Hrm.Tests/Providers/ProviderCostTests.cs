using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Tests.Providers;

public sealed class ProviderCostTests
{
    private static ServiceProvider Services(IAiCliRunner runner, Budget budget)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder().Build());
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.RemoveAll<DbContextOptions>();
        var db = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(db));
        services.AddSingleton<IAiCliRunner>(runner);
        services.AddSingleton<IBudgetGuard>(budget);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task EveryPhysicalRetryIsPricedAndSettledSeparatelyWithProviderMetadata()
    {
        var budget = new Budget();
        var runner = new Runner();
        var time = new ManualProviderTime();
        await using var services = Services(runner, budget);
        using var scope = services.CreateScope();
        var cost = scope.ServiceProvider.GetRequiredService<IDispatchCostRunner>();
        var work = Guid.NewGuid();
        var task = ProviderTestSupport
            .Coordinator(ProviderTestSupport.Registry(), time)
            .ExecuteAsync(
                "executor",
                ProviderTestSupport.Decision(),
                async (decision, ct) =>
                {
                    var result = await cost.RunAsync(
                        ProviderTestSupport.Request() with
                        {
                            Model = decision.Model,
                        },
                        new(work, "026", "PKG", decision.Tier),
                        ct
                    );
                    if (result.ProviderFailure is { } failure)
                        throw new ProviderExecutionException(failure, result.AgentRunId);
                    return result;
                },
                (wait, ct) => cost.SetProviderWaitAsync(work, wait, ct),
                default
            );
        for (var i = 0; i < 2; i++)
            time.Advance(await time.NextDelayAsync());
        _ = await task.WaitAsync(TimeSpan.FromSeconds(5));
        using var verify = services.CreateScope();
        verify
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(DefaultIds.TenantId, "verify");
        var rows = await verify
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .AgentRuns.ToListAsync();
        Assert.Equal(3, rows.Count);
        Assert.Equal(0.03m, rows.Sum(r => r.CostUsd));
        Assert.Equal(
            2,
            rows.Count(r => r.FailureKind == "RateLimited" && r.Status == AgentRunStatus.Failed)
        );
        Assert.Equal(3, budget.Outcomes.Count);
        Assert.All(budget.Outcomes, o => Assert.Equal(0.01m, o!.CostUsd));
    }

    [Fact]
    public async Task CircuitRejectionDoesNotEstimateTokensOrSpendReservation()
    {
        var budget = new Budget();
        await using var services = Services(new RejectedRunner(), budget);
        var result = await services
            .GetRequiredService<IDispatchCostRunner>()
            .RunAsync(
                ProviderTestSupport.Request(),
                new(Guid.NewGuid(), "026", "PKG", ModelTier.T2),
                default
            );
        Assert.False(result.InvocationStarted);
        Assert.Single(budget.Outcomes);
        Assert.Null(budget.Outcomes[0]);
        using var verify = services.CreateScope();
        verify
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(DefaultIds.TenantId, "verify");
        var row = await verify
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .AgentRuns.SingleAsync();
        Assert.Null(row.InputTokens);
        Assert.Null(row.CostUsd);
        Assert.Equal("CircuitOpen", row.FailureKind);
    }

    [Fact]
    public async Task CancellationBeforeGateAdmissionReleasesReservationWithoutCharging()
    {
        var runner = new WaitingRunner();
        var budget = new Budget();
        await using var services = Services(runner, budget);
        using var cancel = new CancellationTokenSource();
        var task = services
            .GetRequiredService<IDispatchCostRunner>()
            .RunAsync(
                ProviderTestSupport.Request(),
                new(Guid.NewGuid(), "026", "PKG", ModelTier.T2),
                cancel.Token
            );
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Single(budget.Outcomes);
        Assert.Null(budget.Outcomes[0]);
    }

    [Fact]
    public async Task FallbackReservesAndRecordsTheActualModelAndTier()
    {
        var budget = new Budget();
        var runner = new QuotaRunner();
        await using var services = Services(runner, budget);
        var policy = ProviderTestSupport.Policy();
        policy.Vendor = "anthropic";
        policy.Fallback =
        [
            new()
            {
                Cli = "claude",
                Model = "claude-opus-5-5",
                Tier = nameof(ModelTier.T3),
            },
        ];
        var registry = ProviderTestSupport.Registry(policy);
        var fallback = new Hrm.Infrastructure.Providers.ProviderFallbackRouter(
            registry,
            Microsoft.Extensions.Options.Options.Create(new RoutingOptions()),
            Microsoft.Extensions.Options.Options.Create(
                new AiCliOptions { Providers = new() { ["claude"] = new() } }
            )
        );
        var cost = services.GetRequiredService<IDispatchCostRunner>();
        var work = Guid.NewGuid();
        await ProviderTestSupport
            .Coordinator(registry, new ManualProviderTime(), fallback)
            .ExecuteAsync(
                "executor",
                ProviderTestSupport.Decision(model: "claude-sonnet-5-5"),
                async (actual, token) =>
                {
                    var result = await cost.RunAsync(
                        ProviderTestSupport.Request() with
                        {
                            Cli = actual.Cli,
                            Model = actual.Model,
                        },
                        new(work, "026", "PKG", actual.Tier),
                        token
                    );
                    if (result.ProviderFailure is { } failure)
                        throw new ProviderExecutionException(failure, result.AgentRunId);
                    return result;
                },
                null,
                default
            );
        Assert.Equal(
            new[] { "claude-sonnet-5-5", "claude-opus-5-5" },
            budget.Contexts.Select(c => c.Model)
        );
        using var verify = services.CreateScope();
        verify
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(DefaultIds.TenantId, "verify");
        var rows = await verify
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .AgentRuns.OrderBy(r => r.StartedUtc)
            .ToListAsync();
        Assert.Equal(new[] { "T2", "T3" }, rows.Select(r => r.Tier));
        Assert.Equal("claude-opus-5-5", rows[1].Model);
        Assert.Equal(AgentRunStatus.Completed, rows[1].Status);
    }

    private sealed class QuotaRunner : IAiCliRunner
    {
        private int _calls;

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            Task.FromResult(
                ProviderTestSupport.Result(++_calls == 1 ? 1 : 0) with
                {
                    ProviderFailure = _calls == 1 ? new(ProviderFailureKind.QuotaExhausted) : null,
                }
            );
    }

    private sealed class Budget : IBudgetGuard
    {
        public List<RunCostOutcome?> Outcomes { get; } = [];
        public List<BudgetRunContext> Contexts { get; } = [];

        public Task<BudgetDecision> ReserveAsync(BudgetRunContext context, CancellationToken ct)
        {
            Contexts.Add(context);
            return Task.FromResult(
                new BudgetDecision(true, new BudgetReservation([], 1, CliBilling.PerToken), null)
            );
        }

        public Task SettleAsync(
            BudgetReservation reservation,
            RunCostOutcome? outcome,
            CancellationToken ct
        )
        {
            Outcomes.Add(outcome);
            reservation.Close();
            return Task.CompletedTask;
        }
    }

    private sealed class Runner : IAiCliRunner
    {
        private int _calls;

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            var failure = ++_calls <= 2;
            return Task.FromResult(
                new AiCliResult(
                    failure ? 1 : 0,
                    "{\"type\":\"result\",\"usage\":{\"input_tokens\":100,\"output_tokens\":20},\"total_cost_usd\":0.01}",
                    "",
                    false,
                    TimeSpan.Zero,
                    false
                )
                {
                    ProviderFailure = failure ? new(ProviderFailureKind.RateLimited) : null,
                }
            );
        }
    }

    private sealed class RejectedRunner : IProviderAwareAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            Task.FromResult(
                ProviderTestSupport.Result(-2) with
                {
                    ProviderFailure = new(ProviderFailureKind.CircuitOpen),
                    InvocationStarted = false,
                }
            );
    }

    private sealed class WaitingRunner : IProviderAwareAiCliRunner
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }
}
