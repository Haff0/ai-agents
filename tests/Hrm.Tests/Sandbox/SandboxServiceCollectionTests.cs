using ConnectAI.DependencyInjection;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Sandbox;

public class SandboxServiceCollectionTests
{
    private static ServiceProvider Build(
        Dictionary<string, string?> values,
        Action<IServiceCollection>? pre = null
    )
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        pre?.Invoke(services);
        services.AddAiCli(configuration);
        services.AddWorkspaceAndValidation(configuration);
        services.AddSandbox(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void AddSandbox_ReplacesRunnerWithSandboxedRunner()
    {
        using var provider = Build(new Dictionary<string, string?>());

        Assert.IsType<SandboxedAiCliRunner>(provider.GetRequiredService<IAiCliRunner>());
        Assert.Contains(
            provider.GetServices<ISandboxBackend>(),
            b => b.Name == SandboxBackendNames.None && b.IsUnsandboxed
        );
        var names = provider
            .GetServices<ISandboxBackend>()
            .Select(b => b.Name)
            .OrderBy(n => n)
            .ToList();
        Assert.Equal(new[] { "Bubblewrap", "Docker", "JobObject", "None" }, names);
        Assert.NotNull(
            provider.GetRequiredService<Hrm.Infrastructure.Sandbox.Docker.IDockerEgress>()
        );
        Assert.NotNull(provider.GetRequiredService<SandboxStartupGuard>());
    }

    [Fact]
    public void Options_BindFromConfiguration_WithoutAppendingToDefaults()
    {
        using var provider = Build(
            new Dictionary<string, string?>
            {
                ["Sandbox:Backend"] = "Docker",
                ["Sandbox:AllowNoSandbox"] = "true",
                ["Sandbox:Priority:0"] = "JobObject",
                ["Sandbox:TierLimits:T2:MemoryMb"] = "1234",
                ["Sandbox:ProviderDomains:claude:0"] = "proxy.example.com",
                ["Sandbox:Docker:Image"] = "my/image:1",
                ["Sandbox:Reaper:GraceSeconds"] = "7",
            }
        );

        var options = provider.GetRequiredService<IOptions<SandboxOptions>>().Value;

        Assert.Equal("Docker", options.Backend);
        Assert.True(options.AllowNoSandbox);
        Assert.Equal(new[] { "JobObject" }, options.EffectivePriority);
        Assert.Equal(1234, options.TierLimits[ModelTier.T2].MemoryMb);
        Assert.Equal(8192, options.TierLimits[ModelTier.T3].MemoryMb);
        Assert.Equal(new[] { "proxy.example.com" }, options.DomainsFor("claude"));
        Assert.Equal(new[] { "api.openai.com" }, options.DomainsFor("codex"));
        Assert.Equal("my/image:1", options.Docker.Image);
        Assert.Equal(7, options.Reaper.GraceSeconds);
    }

    [Fact]
    public void HostEnvironment_PreRegisteredByTheHost_Wins()
    {
        using var provider = Build(
            new Dictionary<string, string?>(),
            services =>
                services.AddSingleton<ISandboxEnvironment>(new SandboxEnvironment("Staging"))
        );

        var environment = provider.GetRequiredService<ISandboxEnvironment>();

        Assert.Equal("Staging", environment.Name);
        Assert.False(environment.IsProduction);
    }

    [Fact]
    public void SandboxEnvironment_DefaultsToProduction()
    {
        Assert.True(new SandboxEnvironment(null).IsProduction);
        Assert.True(new SandboxEnvironment("  ").IsProduction);
        Assert.True(new SandboxEnvironment("PRODUCTION").IsProduction);
        Assert.False(new SandboxEnvironment("Development").IsProduction);
    }
}
