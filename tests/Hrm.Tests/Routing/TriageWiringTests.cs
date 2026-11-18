using Hrm.Application;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Routing;

public class CliTriageModelTests
{
    private sealed class StubRunner : IAiCliRunner
    {
        private readonly AiCliResult _result;
        public AiCliRequest? Last { get; private set; }

        public StubRunner(AiCliResult result) => _result = result;

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(_result);
        }
    }

    private static AiCliResult Out(string stdout, int exit = 0, bool timedOut = false) =>
        new(exit, stdout, "", timedOut, TimeSpan.FromMilliseconds(10), false);

    private const string TriageAnswer =
        "{\"complexity\":3,\"tier\":\"T2\",\"risk\":\"low\",\"needs_design\":false,\"confidence\":0.8,\"reasons\":[\"r\"]}";

    [Fact]
    public async Task UsesT0TierAndTriageTimeout()
    {
        var options = Options.Create(new RoutingOptions { TriageTimeoutSeconds = 7 });
        var runner = new StubRunner(Out(TriageAnswer));

        await new CliTriageModel(runner, options).CompleteAsync("PROMPT", default);

        Assert.Equal("claude", runner.Last!.Cli);
        Assert.Equal("claude-haiku-5-5", runner.Last.Model);
        Assert.Equal("PROMPT", runner.Last.Prompt);
        Assert.Equal(
            ("triage/classify", 1),
            (runner.Last.PromptTemplateId, runner.Last.PromptTemplateVersion)
        );
        Assert.Equal(TimeSpan.FromSeconds(7), runner.Last.Timeout);
    }

    [Fact]
    public async Task ClaudeJsonEnvelope_IsUnwrapped_AndParsedByTriage()
    {
        var envelope = System.Text.Json.JsonSerializer.Serialize(
            new { type = "result", result = "```json\n" + TriageAnswer + "\n```" }
        );
        var options = Options.Create(new RoutingOptions());
        var triage = new LlmComplexityTriage(
            new CliTriageModel(new StubRunner(Out(envelope)), options),
            options
        );

        var result = await triage.TriageAsync(
            new RoutingInput("t", "d", Array.Empty<string>()),
            default
        );

        Assert.NotNull(result);
        Assert.Equal(ModelTier.T2, result!.Tier);
    }

    [Fact]
    public async Task PlainTextOutput_IsReturnedAsIs()
    {
        var model = new CliTriageModel(
            new StubRunner(Out("  " + TriageAnswer + "\n")),
            Options.Create(new RoutingOptions())
        );
        Assert.Equal(TriageAnswer, await model.CompleteAsync("p", default));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(-1, true)]
    public async Task CliFailure_IsReportedAsException_SoTriageFallsBack(int exit, bool timedOut)
    {
        var options = Options.Create(new RoutingOptions());
        var model = new CliTriageModel(new StubRunner(Out("", exit, timedOut)), options);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            model.CompleteAsync("p", default)
        );
        Assert.Null(
            await new LlmComplexityTriage(model, options).TriageAsync(
                new RoutingInput("t", "d", Array.Empty<string>()),
                default
            )
        );
    }
}

public class TriageResilienceTests
{
    private sealed class HangingModel : ITriageModel
    {
        // Ignores the cancellation token on purpose: a CLI wrapper that does not honour it must still not block routing.
        public Task<string> CompleteAsync(string prompt, CancellationToken ct) =>
            Task.Delay(TimeSpan.FromSeconds(60)).ContinueWith(_ => "{}");
    }

    [Fact]
    public async Task NonCooperativeHang_IsCutOffAtTimeout_AndRouterFallsBackToT2()
    {
        var opts = Options.Create(new RoutingOptions { TriageTimeoutSeconds = 1 });
        var router = new ModelRouter(
            new LlmComplexityTriage(new HangingModel(), opts),
            new RuleBasedGuard(opts),
            opts
        );

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var decision = await router.RouteAsync(
            new RoutingInput("Add endpoint", "simple", Array.Empty<string>()),
            default
        );

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"routing took {sw.Elapsed}");
        Assert.Equal(ModelTier.T2, decision.Tier);
        Assert.Equal(RoutingSource.Fallback, decision.Source);
    }

    [Fact]
    public async Task TriageComponentThrowing_StillRoutesWithFallback()
    {
        var opts = Options.Create(new RoutingOptions());
        var router = new ModelRouter(new ThrowingTriage(), new RuleBasedGuard(opts), opts);

        var decision = await router.RouteAsync(
            new RoutingInput("t", "d", Array.Empty<string>()),
            default
        );

        Assert.Equal(ModelTier.T2, decision.Tier);
        Assert.Equal(RoutingSource.Fallback, decision.Source);
    }

    private sealed class ThrowingTriage : IComplexityTriage
    {
        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            throw new InvalidOperationException("boom");
    }

    [Theory]
    [InlineData("Add login page")]
    [InlineData("Switch to OAuth2")]
    [InlineData("Validate the JWT audience")]
    [InlineData("Encrypt data at rest")]
    [InlineData("Change CI/CD pipeline")]
    [InlineData("Rotate API key")]
    public async Task SecurityKeywords_ForceT3_EvenWhenTriageSaysT1(string title)
    {
        var opts = Options.Create(new RoutingOptions());
        var triage = new FixedTriage(
            new TriageResult(1, ModelTier.T1, "low", false, 0.95, new[] { "easy" })
        );
        var router = new ModelRouter(triage, new RuleBasedGuard(opts), opts);

        var decision = await router.RouteAsync(
            new RoutingInput(title, "", Array.Empty<string>()),
            default
        );

        Assert.True(decision.Tier >= ModelTier.T3, $"{title} => {decision.Tier}");
        Assert.Equal(RoutingSource.Rule, decision.Source);
    }

    private sealed class FixedTriage : IComplexityTriage
    {
        private readonly TriageResult _result;

        public FixedTriage(TriageResult result) => _result = result;

        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult<TriageResult?>(_result);
    }
}

public class RoutingDependencyInjectionTests
{
    [Fact]
    public void Worker_Composition_ResolvesExecutorWithRouterTriageAndLog()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] =
                        "Host=localhost;Database=unused;Username=unused",
                    ["Routing:TriageTimeoutSeconds"] = "3",
                    ["Routing:Tiers:T2:Model"] = "custom-sonnet",
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddInfrastructure(configuration);
        services.AddApplication();

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true }
        );
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<CliWorkRequestExecutor>());
        Assert.IsType<EfRoutingDecisionLog>(
            scope.ServiceProvider.GetRequiredService<IRoutingDecisionLog>()
        );
        Assert.IsType<ModelRouter>(scope.ServiceProvider.GetRequiredService<IModelRouter>());
        Assert.IsType<CachingComplexityTriage>(provider.GetRequiredService<IComplexityTriage>());
        Assert.IsType<CliTriageModel>(provider.GetRequiredService<ITriageModel>());

        var routing = provider.GetRequiredService<IOptions<RoutingOptions>>().Value;
        Assert.Equal(3, routing.TriageTimeoutSeconds);
        Assert.Equal("custom-sonnet", routing.Tiers[ModelTier.T2].Model); // override of one key keeps the other defaults
        Assert.Equal("claude-opus-5-5", routing.Tiers[ModelTier.T3].Model);
    }

    [Fact]
    public void CacheDisabled_UsesLlmTriageDirectly()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["Routing:TriageCacheMinutes"] = "0" }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<ITriageModel, CliTriageModel>();
        services.AddSingleton<IAiCliRunner>(new NoRunner());
        services.AddComplexityRouting(configuration);

        using var provider = services.BuildServiceProvider();

        Assert.IsType<LlmComplexityTriage>(provider.GetRequiredService<IComplexityTriage>());
    }

    private sealed class NoRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
