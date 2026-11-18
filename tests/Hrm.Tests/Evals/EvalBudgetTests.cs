using ConnectAI.Cli.Usage;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;
using Hrm.Evals;
using Hrm.Infrastructure.Cost;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Evals;

public sealed class EvalBudgetTests
{
    private sealed class Cli(string output) : IAiCliRunner
    {
        public int Calls;

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new AiCliResult(0, output, "", false, TimeSpan.Zero, false));
        }
    }

    private static readonly AiCliRequest Request = new(
        "claude",
        "unknown-test-model",
        "prompt",
        ".",
        TimeSpan.FromSeconds(1)
    );

    private static EvalBudget Budget(decimal usd, int calls = 5, bool subscription = false)
    {
        var pricing = new PricingOptions();
        if (subscription)
            pricing.Billing["claude"] = CliBilling.Subscription;
        return new(
            usd,
            calls,
            new CostCalculator(Options.Create(pricing), Options.Create(new CostOptions())),
            new[] { new CliUsageParserAdapter(new ClaudeUsageParser()) }
        );
    }

    private static string Cost(decimal usd) =>
        "{\"type\":\"result\",\"usage\":{\"input_tokens\":1,\"output_tokens\":1},\"total_cost_usd\":"
        + usd.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + "}";

    [Fact]
    public async Task Insufficient_reservation_never_invokes_provider()
    {
        var cli = new Cli(Cost(0.01m));
        var budget = Budget(0.49m);
        await Assert.ThrowsAsync<EvalBudgetException>(() =>
            budget.RunAsync(cli, Request, ModelTier.T2, default)
        );
        Assert.Equal(0, cli.Calls);
        Assert.Equal(0, budget.Snapshot.Calls);
    }

    [Fact]
    public async Task Known_cost_refunds_reservation_but_run_cap_still_applies()
    {
        var cli = new Cli(Cost(0.01m));
        var budget = Budget(1, 2);
        await budget.RunAsync(cli, Request, ModelTier.T2, default);
        await budget.RunAsync(cli, Request, ModelTier.T2, default);
        Assert.Equal(0.02m, budget.Snapshot.AccountedUsd);
        await Assert.ThrowsAsync<EvalBudgetException>(() =>
            budget.RunAsync(cli, Request, ModelTier.T2, default)
        );
        Assert.Equal(2, cli.Calls);
    }

    [Fact]
    public async Task Unknown_usage_is_not_zero_and_stops_next_call()
    {
        var cli = new Cli("no usage");
        var budget = Budget(1);
        await budget.RunAsync(cli, Request, ModelTier.T2, default);
        Assert.Equal(0.5m, budget.Snapshot.AccountedUsd);
        Assert.Equal("UnknownCallCost", budget.Snapshot.StopReason);
        await Assert.ThrowsAsync<EvalBudgetException>(() =>
            budget.RunAsync(cli, Request, ModelTier.T2, default)
        );
        Assert.Equal(1, cli.Calls);
    }

    [Fact]
    public async Task Actual_overrun_is_recorded_and_further_calls_are_blocked()
    {
        var cli = new Cli(Cost(1.2m));
        var budget = Budget(1);
        await budget.RunAsync(cli, Request, ModelTier.T2, default);
        Assert.Equal(1.2m, budget.Snapshot.AccountedUsd);
        Assert.Equal("ReportedCostExceededBudget", budget.Snapshot.StopReason);
        await Assert.ThrowsAsync<EvalBudgetException>(() =>
            budget.RunAsync(cli, Request, ModelTier.T2, default)
        );
    }

    [Fact]
    public async Task Subscription_is_run_limited_even_without_usage()
    {
        var cli = new Cli("no usage");
        var budget = Budget(1, 1, true);
        await budget.RunAsync(cli, Request, ModelTier.T2, default);
        Assert.Equal(0m, budget.Snapshot.AccountedUsd);
        Assert.Null(budget.Snapshot.StopReason);
        await Assert.ThrowsAsync<EvalBudgetException>(() =>
            budget.RunAsync(cli, Request, ModelTier.T2, default)
        );
    }

    [Fact]
    public async Task Already_cancelled_call_does_not_reserve_or_invoke()
    {
        var cli = new Cli(Cost(0.01m));
        var budget = Budget(1);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            budget.RunAsync(cli, Request, ModelTier.T2, cancelled.Token)
        );
        Assert.Equal(0, cli.Calls);
        Assert.Equal(0m, budget.Snapshot.AccountedUsd);
    }
}
