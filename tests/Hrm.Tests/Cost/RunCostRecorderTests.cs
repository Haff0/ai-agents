using ConnectAI.Cli.Usage;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Cost;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Cost;

public sealed class RunCostRecorderTests
{
    private static RunCostRecorder Recorder(CostOptions? options = null, bool subscription = false)
    {
        options ??= new CostOptions();
        var pricing = new PricingOptions();
        if (subscription)
            pricing.Billing["claude"] = CliBilling.Subscription;
        return new RunCostRecorder(
            new IUsageParser[] { new CliUsageParserAdapter(new ClaudeUsageParser()) },
            new CostCalculator(Options.Create(pricing), Options.Create(options)),
            Options.Create(options)
        );
    }

    private static AgentRun Run(string model = "claude-sonnet-5-5") =>
        AgentRun.Start(Guid.NewGuid(), "claude", model, "T2");

    private static AiCliResult Result(string output) =>
        new(0, output, "", false, TimeSpan.FromSeconds(1), false);

    [Fact]
    public void CliUsageOverridesAgentNumbersAndLengthEstimates()
    {
        var run = Run();
        var usage = Recorder()
            .Capture(
                new RunCostCapture(
                    run,
                    "private prompt",
                    Result(
                        "{\"type\":\"result\",\"usage\":{\"input_tokens\":100,\"output_tokens\":20},\"total_cost_usd\":0.45}"
                    ),
                    new RunUsage(1, 9999, 9999),
                    "completed",
                    TimeSpan.FromSeconds(1)
                )
            );
        Assert.Equal(UsageSources.Cli, usage.Source);
        Assert.Equal(100, run.InputTokens);
        Assert.Equal(20, run.OutputTokens);
        Assert.Equal(0.45m, run.CostUsd);
    }

    [Fact]
    public void MissingCliUsageUsesAgentNumbers_AndUnknownModelsHaveExplanation()
    {
        var run = Run("unknown-model");
        var usage = Recorder()
            .Capture(
                new RunCostCapture(
                    run,
                    "prompt",
                    Result("done"),
                    new RunUsage(1, 100, 20),
                    "completed",
                    TimeSpan.Zero
                )
            );
        Assert.Equal(UsageSources.Result, usage.Source);
        Assert.Equal(100, run.InputTokens);
        Assert.Null(run.CostUsd);
        Assert.Contains("No pricing", run.CostNote);
    }

    [Fact]
    public void MissingUsageEstimatesFromLength_WithoutStoringPrompt()
    {
        var run = Run();
        var usage = Recorder()
            .Capture(
                new RunCostCapture(
                    run,
                    new string('p', 400),
                    Result(new string('o', 80)),
                    null,
                    "failed",
                    TimeSpan.Zero
                )
            );
        Assert.Equal(UsageSources.Estimated, usage.Source);
        Assert.Equal(100, run.InputTokens);
        Assert.Equal(20, run.OutputTokens);
        Assert.DoesNotContain(new string('p', 100), run.CostNote);
    }

    [Fact]
    public void NoCliResultDoesNotFabricateUsageOrSpend()
    {
        var run = Run();
        Recorder()
            .Capture(new RunCostCapture(run, "prompt", null, null, "cancelled", TimeSpan.Zero));
        Assert.Equal(UsageSources.None, run.UsageSource);
        Assert.Null(run.CostUsd);
        Assert.NotNull(run.CostNote);
    }

    [Fact]
    public void SubscriptionNeverUsesCliDollarFigures()
    {
        var run = Run();
        Recorder(subscription: true)
            .Capture(
                new RunCostCapture(
                    run,
                    "prompt",
                    Result(
                        "{\"type\":\"result\",\"usage\":{\"input_tokens\":100,\"output_tokens\":20},\"total_cost_usd\":5}"
                    ),
                    null,
                    "completed",
                    TimeSpan.Zero
                )
            );
        Assert.Equal(100, run.InputTokens);
        Assert.Null(run.CostUsd);
        Assert.Contains("subscription", run.CostNote);
    }

    [Fact]
    public void ExplicitlyDisabledCostTrackingHasNullUsageWithReason()
    {
        var run = Run();
        Recorder(new CostOptions { Enabled = false })
            .Capture(
                new RunCostCapture(
                    run,
                    "prompt",
                    Result("done"),
                    new RunUsage(1, 100, 20),
                    "completed",
                    TimeSpan.Zero
                )
            );
        Assert.Null(run.CostUsd);
        Assert.Contains("disabled", run.CostNote);
    }
}
