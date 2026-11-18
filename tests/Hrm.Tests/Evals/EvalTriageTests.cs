using ConnectAI.Cli.Usage;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;
using Hrm.Evals;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Routing;
using Hrm.Tests.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Evals;

public sealed class EvalTriageTests
{
    private sealed class ModelDouble(EvalCase c) : IAiCliRunner
    {
        public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            if (request.Model == "triage-control")
                return new(
                    0,
                    """
                    {"result":"{\"complexity\":1,\"tier\":\"T1\",\"risk\":\"low\",\"needs_design\":false,\"confidence\":0.9,\"reasons\":[\"local test\"]}","usage":{"input_tokens":40,"output_tokens":10},"total_cost_usd":0.001}
                    """,
                    "",
                    false,
                    TimeSpan.FromMilliseconds(10),
                    false
                );
            var result = await new GoldenFixtureRunner(c).RunAsync(request, ct);
            return result with
            {
                Stdout =
                    "{\"usage\":{\"input_tokens\":100,\"output_tokens\":20},\"total_cost_usd\":0.004}",
            };
        }
    }

    [Fact]
    public async Task Production_llm_triage_selects_tier_and_is_included_in_shared_cost_and_call_limits()
    {
        var c = EvalCaseLoader.Load(Path.Combine(RepoRoot.Path(), "evals/golden/pagination"));
        var cli = new ModelDouble(c);
        var calculator = new CostCalculator(
            Options.Create(new PricingOptions()),
            Options.Create(new CostOptions())
        );
        var parsers = new IUsageParser[] { new CliUsageParserAdapter(new ClaudeUsageParser()) };
        var budget = new EvalBudget(2, 2, calculator, parsers);
        var meter = new EvalTriageMeter(cli, budget, calculator, parsers);
        var options = new RoutingOptions();
        options.Tiers[ModelTier.T0].Model = "triage-control";
        var opts = Options.Create(options);
        var router = new ModelRouter(
            new LlmComplexityTriage(new CliTriageModel(meter, opts), opts),
            new RuleBasedGuard(opts),
            opts
        );
        var runner = new EvalRunner(
            router,
            _ => cli,
            parsers,
            calculator,
            budget,
            triageMeter: meter
        );
        var result = await runner.RunAsync(c, "unit-control", default);
        Assert.True(result.Passed);
        Assert.Equal("T1", result.Tier);
        Assert.Equal(0.001m, result.Triage!.CostUsd);
        Assert.Equal(0.005m, result.TotalCostUsd);
        Assert.Equal(140, result.TotalInputTokens);
        Assert.Equal(30, result.TotalOutputTokens);
        Assert.Equal(2, budget.Snapshot.Calls);
        Assert.Equal(0.005m, budget.Snapshot.AccountedUsd);
    }
}
