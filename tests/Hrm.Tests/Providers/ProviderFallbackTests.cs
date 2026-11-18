using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Routing;
using Hrm.Infrastructure.Providers;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Providers;

public sealed class ProviderFallbackTests
{
    private static ProviderFallbackRouter Router(
        List<ProviderFallback> chain,
        ICliAvailability? availability = null,
        string? vendor = "anthropic"
    )
    {
        var p = ProviderTestSupport.Policy();
        p.Fallback = chain;
        p.Vendor = vendor;
        return new(
            ProviderTestSupport.Registry(p),
            Options.Create(new RoutingOptions()),
            Options.Create(
                new AiCliOptions
                {
                    Providers = new() { ["claude"] = new(), ["codex"] = new() },
                }
            ),
            availability
        );
    }

    private static ProviderFallback Target(ModelTier tier = ModelTier.T3) =>
        new()
        {
            Cli = "claude",
            Model = tier == ModelTier.T1 ? "claude-haiku-5-5" : "claude-opus-5-5",
            Tier = tier.ToString(),
        };

    [Fact]
    public void SameVendorRegisteredModelCanFallbackWithoutLosingProjectPolicy()
    {
        var policy = new ProjectRoutingPolicy(
            ["claude"],
            ["model", "claude-opus-5-5"],
            ModelTier.T3
        );
        var initial = ProviderTestSupport.Decision(policy: policy);
        var next = Router([Target()]).Next(initial, initial, new HashSet<string>());
        Assert.NotNull(next);
        Assert.Equal(ModelTier.T3, next.Tier);
        Assert.Equal("claude-opus-5-5", next.Model);
        Assert.Same(policy, next.Policy);
        Assert.Equal(RoutingSource.Fallback, next.Source);
    }

    [Theory]
    [InlineData("tier")]
    [InlineData("model")]
    [InlineData("cli")]
    [InlineData("visited")]
    [InlineData("downgrade")]
    [InlineData("unavailable")]
    public void FallbackCannotBypassPolicyOrUseUnavailableOrAlreadyTriedTarget(string blocked)
    {
        var target = blocked == "downgrade" ? Target(ModelTier.T1) : Target();
        var policy = new ProjectRoutingPolicy(
            blocked == "cli" ? ["codex"] : null,
            blocked == "model" ? ["model"] : null,
            blocked == "tier" ? ModelTier.T2 : ModelTier.T4
        );
        var initial = ProviderTestSupport.Decision(policy: policy);
        var visited = new HashSet<string>();
        if (blocked == "visited")
            visited.Add(ProviderFallbackRouter.Identity(target.Cli, target.Model));
        Assert.Null(
            Router([target], blocked == "unavailable" ? new Unavailable() : null)
                .Next(initial, initial, visited)
        );
    }

    [Fact]
    public void VendorSpoofOrUnregisteredFallbackFailsAtStartup()
    {
        Assert.Throws<InvalidOperationException>(() => Router([Target()], vendor: "openai"));
        Assert.Throws<InvalidOperationException>(() =>
            Router([
                new()
                {
                    Cli = "codex",
                    Model = "claude-opus-5-5",
                    Tier = nameof(ModelTier.T3),
                },
            ])
        );
        Assert.Throws<InvalidOperationException>(() =>
            Router([
                new()
                {
                    Cli = "claude",
                    Model = "unregistered",
                    Tier = nameof(ModelTier.T3),
                },
            ])
        );
    }

    [Fact]
    public void BlankVendorIdentityCannotEnableAnAmbiguousFallback()
    {
        var policy = ProviderTestSupport.Policy();
        policy.Vendor = "";
        Assert.Throws<InvalidOperationException>(() => ProviderTestSupport.Registry(policy));
    }

    [Fact]
    public async Task QuotaCanSwitchToExplicitTargetButAuthCannot()
    {
        var time = new ManualProviderTime();
        var registry = ProviderTestSupport.Registry();
        var coordinator = ProviderTestSupport.Coordinator(registry, time, Router([Target()]));
        var seen = new List<RoutingDecision>();
        var value = await coordinator.ExecuteAsync(
            "executor",
            ProviderTestSupport.Decision(),
            (decision, _) =>
            {
                seen.Add(decision);
                if (seen.Count == 1)
                    throw new ProviderExecutionException(new(ProviderFailureKind.QuotaExhausted));
                return Task.FromResult(decision.Model);
            },
            null,
            default
        );
        Assert.Equal("claude-opus-5-5", value);
        Assert.Equal(new[] { ModelTier.T2, ModelTier.T3 }, seen.Select(s => s.Tier));
        seen.Clear();
        await Assert.ThrowsAsync<ProviderExecutionException>(() =>
            coordinator.ExecuteAsync<string>(
                "executor",
                ProviderTestSupport.Decision(),
                (decision, _) =>
                {
                    seen.Add(decision);
                    throw new ProviderExecutionException(new(ProviderFailureKind.AuthExpired));
                },
                null,
                default
            )
        );
        Assert.Single(seen);
    }

    [Fact]
    public void CrossVendorTargetIsRejectedEvenWhenItsModelAndTierAreRegistered()
    {
        var p = ProviderTestSupport.Policy();
        p.Vendor = "anthropic";
        p.Fallback =
        [
            new()
            {
                Cli = "codex",
                Model = "gpt-model",
                Tier = nameof(ModelTier.T3),
            },
        ];
        var routing = new RoutingOptions();
        routing.Tiers[ModelTier.T3] = new() { Cli = "codex", Model = "gpt-model" };
        Assert.Throws<InvalidOperationException>(() =>
            new ProviderFallbackRouter(
                ProviderTestSupport.Registry(p),
                Options.Create(routing),
                Options.Create(
                    new AiCliOptions
                    {
                        Providers = new() { ["claude"] = new(), ["codex"] = new() },
                    }
                )
            )
        );
    }

    [Fact]
    public async Task QuotaHeldPrimaryCanUseExplicitSameVendorAlternativeThroughTheRealGate()
    {
        var p = ProviderTestSupport.Policy();
        p.Vendor = "anthropic";
        p.Fallback =
        [
            new()
            {
                Cli = "aider",
                Model = "claude-opus-5-5",
                Tier = nameof(ModelTier.T3),
            },
        ];
        var registry = new ProviderPolicyRegistry(
            Options.Create(
                new ProviderResilienceOptions
                {
                    Policies = new()
                    {
                        ["claude"] = p,
                        ["aider"] = new() { Vendor = "anthropic" },
                    },
                }
            )
        );
        var routing = new RoutingOptions();
        routing.Tiers[ModelTier.T3] = new() { Cli = "aider", Model = "claude-opus-5-5" };
        var fallback = new ProviderFallbackRouter(
            registry,
            Options.Create(routing),
            Options.Create(
                new AiCliOptions
                {
                    Providers = new() { ["claude"] = new(), ["aider"] = new() },
                }
            )
        );
        var time = new ManualProviderTime();
        using var gate = new ProviderGate(registry, time);
        var inner = new QuotaThenAlternative();
        var runner = new ProviderAwareAiCliRunner(
            inner,
            gate,
            new QuotaClassifier(),
            time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ProviderAwareAiCliRunner>.Instance
        );
        var used = await ProviderTestSupport
            .Coordinator(registry, time, fallback)
            .ExecuteAsync(
                "executor",
                ProviderTestSupport.Decision(),
                async (actual, ct) =>
                {
                    var result = await runner.RunAsync(
                        ProviderTestSupport.Request() with
                        {
                            Cli = actual.Cli,
                            Model = actual.Model,
                        },
                        ct
                    );
                    if (result.ProviderFailure is { } failure)
                        throw new ProviderExecutionException(failure);
                    return actual;
                },
                null,
                default
            );
        Assert.Equal(new[] { "claude", "aider" }, inner.Seen);
        Assert.Equal("aider", used.Cli);
        Assert.Equal(ModelTier.T3, used.Tier);
    }

    private sealed class QuotaThenAlternative : IAiCliRunner
    {
        public List<string> Seen { get; } = [];

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Seen.Add(request.Cli);
            return Task.FromResult(ProviderTestSupport.Result(request.Cli == "claude" ? 1 : 0));
        }
    }

    private sealed class QuotaClassifier : IProviderErrorClassifier
    {
        public ProviderFailure? Classify(string cli, AiCliResult result, DateTime nowUtc) =>
            result.ExitCode == 0 ? null : new(ProviderFailureKind.QuotaExhausted);
    }

    private sealed class Unavailable : ICliAvailability
    {
        public bool HasProbed => true;

        public bool IsAvailable(string cli) => false;

        public bool AnyAvailable => false;
        public IReadOnlyList<CliProbeResult> Results => [];
    }
}
