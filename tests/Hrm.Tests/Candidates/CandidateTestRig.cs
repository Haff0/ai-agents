using System.Collections.Concurrent;
using Hrm.Application;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Validation;
using Hrm.Domain.Cost;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Dispatch;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Dispatch;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Tests.Candidates;

internal sealed class CandidateTestRig
{
    public Budget BudgetGuard { get; } = new();
    public Runner Cli { get; } = new();
    public Verifier Validation { get; } = new();
    public Reviewer Review { get; } = new();

    public ServiceProvider Services(
        string root,
        Dictionary<string, string?>? config = null,
        Action<IServiceCollection>? configure = null
    )
    {
        var values = new Dictionary<string, string?>
        {
            ["Candidates:Enabled"] = "true",
            ["Candidates:StopEarly"] = "false",
            ["Candidates:MaxParallel"] = "3",
            ["Workspace:RootPath"] = root,
            ["Workspace:AllowFileRepos"] = "true",
            ["Repair:Enabled"] = "false",
        };
        foreach (var pair in config ?? [])
            values[pair.Key] = pair.Value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddApplication().AddInfrastructure(configuration).AddDispatch(configuration);
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.RemoveAll<DbContextOptions>();
        var db = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(db));
        services.RemoveAll<IPromptContextBuilder>();
        services.RemoveAll<IMemorySuggestionService>();
        services.AddSingleton<IAiCliRunner>(Cli);
        services.AddSingleton<IBudgetGuard>(BudgetGuard);
        services.AddSingleton<IModelRouter, Router>();
        services.AddSingleton<IProviderResilience, Provider>();
        services.AddSingleton<IRunResultValidator, Contract>();
        services.AddSingleton<IRepairValidator>(Validation);
        services.AddSingleton<IPackageReviewer>(Review);
        services.AddSingleton<IIntegrationVerifier, Lint>();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public static PackageExecutionRequest Request(string? repo = null) =>
        new(Pkg.Make("P", scope: ["src/**"]) with { Candidates = 3 }, Guid.NewGuid(), repo, "main");

    public static CandidateExecution[] Executions(PackageExecutionRequest request) =>
        Enumerable
            .Range(1, 3)
            .Select(i => new CandidateExecution(
                request,
                CandidatePolicyScoreTests.Decision(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                i
            ))
            .ToArray();

    public static void Tenant(IServiceProvider services, Guid? tenant = null) =>
        services
            .GetRequiredService<ITenantContextAccessor>()
            .SetTenant(tenant ?? DefaultIds.TenantId, "test");

    internal sealed class Budget : IBudgetGuard
    {
        public int DenyAt { get; set; }
        private int _calls;
        public ConcurrentBag<BudgetRunContext> Contexts { get; } = new();

        public sealed record Settlement(BudgetReservation Reservation, RunCostOutcome? Outcome);

        public ConcurrentBag<Settlement> Settled { get; } = new();

        public Task<BudgetDecision> ReserveAsync(BudgetRunContext context, CancellationToken ct)
        {
            Contexts.Add(context);
            if (Interlocked.Increment(ref _calls) == DenyAt)
                return Task.FromResult(
                    new BudgetDecision(
                        false,
                        null,
                        new(
                            new(
                                BudgetScope.Request,
                                "request",
                                false,
                                1,
                                0,
                                0,
                                0,
                                null,
                                false,
                                "cap"
                            ),
                            1,
                            "BudgetExceeded"
                        )
                    )
                );
            return Task.FromResult(new BudgetDecision(true, new([], 1, CliBilling.PerToken), null));
        }

        public Task SettleAsync(
            BudgetReservation reservation,
            RunCostOutcome? outcome,
            CancellationToken ct
        )
        {
            if (reservation.TryClose())
                Settled.Add(new(reservation, outcome));
            return Task.CompletedTask;
        }
    }

    internal sealed class Runner : IAiCliRunner
    {
        public ConcurrentBag<AiCliRequest> Calls { get; } = new();
        public Func<AiCliRequest, CancellationToken, Task>? Behavior { get; set; }

        public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Calls.Add(request);
            if (Behavior is not null)
                await Behavior(request, ct);
            return new(
                0,
                "{\"type\":\"result\",\"usage\":{\"input_tokens\":100,\"output_tokens\":20},\"total_cost_usd\":0.01}",
                "",
                false,
                TimeSpan.Zero,
                false
            );
        }
    }

    private sealed class Router : IModelRouter
    {
        public Task<RoutingDecision> RouteAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult(CandidatePolicyScoreTests.Decision());

        public RoutingDecision? Escalate(RoutingDecision current) =>
            current.Tier >= ModelTier.T4
                ? null
                : current with
                {
                    Tier = current.Tier + 1,
                    Model = "claude-opus-5-5",
                };
    }

    private sealed class Provider : IProviderResilience
    {
        private sealed class Empty : IDisposable
        {
            public void Dispose() { }
        }

        public IDisposable BeginOperation() => new Empty();

        public Task<T> ExecuteAsync<T>(
            string role,
            RoutingDecision decision,
            Func<RoutingDecision, CancellationToken, Task<T>> attempt,
            Func<ProviderWait, CancellationToken, Task>? onWait,
            CancellationToken ct
        ) => attempt(decision, ct);
    }

    private sealed class Contract : IRunResultValidator
    {
        public Task<ValidationReport> ValidateAsync(
            RunValidationInput input,
            CancellationToken ct
        ) =>
            Task.FromResult(
                new ValidationReport(
                    true,
                    [],
                    new(
                        "1",
                        input.ExpectedPackageId,
                        "completed",
                        "Agent claims success",
                        [],
                        [new("untrusted agent claim", 0, true)],
                        [],
                        new("claude", "model", "T2"),
                        [],
                        [],
                        new(1, 1, 1)
                    )
                )
            );
    }

    internal sealed class Verifier : IRepairValidator
    {
        public Func<string, RepairVerification> Behavior { get; set; } =
            _ => new(true, "host verified", 10, ExecutedTests: 10);

        public Task<RepairVerification> VerifyAsync(
            string path,
            TimeSpan timeout,
            bool? allowNetwork,
            CancellationToken ct
        ) => Task.FromResult(Behavior(path));
    }

    internal sealed class Reviewer : IPackageReviewer
    {
        public bool Reject { get; set; }

        public Task<ReviewDecision> ReviewAsync(
            PackageReviewRequest request,
            CancellationToken ct
        ) =>
            Task.FromResult(
                new ReviewDecision(
                    Reject ? ReviewDecisionKind.Reject : ReviewDecisionKind.Accept,
                    []
                )
            );
    }

    private sealed class Lint : IIntegrationVerifier
    {
        public Task<IntegrationVerification> VerifyAsync(
            string workDir,
            IReadOnlyList<string> commands,
            TimeSpan timeout,
            CancellationToken ct
        ) => Task.FromResult(new IntegrationVerification(true, "host lint green"));
    }
}
