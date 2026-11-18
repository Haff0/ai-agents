using ConnectAI.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Providers;

public sealed class HaffCliPolicyTests
{
    [Fact]
    public async Task NamespacedChatPolicy_BindsConfigurationAndHasIndependentCircuit()
    {
        var services = new ServiceCollection();
        services.AddProviderPolicies(
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Providers:haff-cli:claude:MaxConcurrency"] = "1",
                        ["Providers:haff-cli:claude:CircuitFailureThreshold"] = "1",
                    }
                )
                .Build()
        );
        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<ProviderPolicyRegistry>();
        var policy = registry.Get("haff-cli:claude");
        Assert.Equal(1, policy.MaxConcurrency);
        Assert.Equal(1, policy.CircuitFailureThreshold);
        Assert.Equal(0, policy.MaxRetries);
        Assert.Empty(policy.Fallback);
        var gate = provider.GetRequiredService<IProviderGate>();
        using (var lease = (await gate.EnterAsync("haff-cli:claude", default)).Lease!)
            lease.Report(new(AiProviderFailureKind.Overloaded), false);
        Assert.Null((await gate.EnterAsync("haff-cli:claude", default)).Lease);
        using var other = (await gate.EnterAsync("claude", default)).Lease;
        Assert.NotNull(other);
    }

    [Fact]
    public void ArbitraryColonNamespace_IsStillRejected()
    {
        var options = new ProviderResilienceOptions();
        options.Policies["untrusted:cli"] = new();
        Assert.Throws<InvalidOperationException>(() =>
            new ProviderPolicyRegistry(Options.Create(options))
        );
    }
}
