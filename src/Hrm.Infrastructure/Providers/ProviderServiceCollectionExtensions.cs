using ConnectAI.DependencyInjection;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Providers;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Providers;

public static class ProviderServiceCollectionExtensions
{
    public static IServiceCollection AddProviderResilience(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.AddProviderPolicies(configuration);
        services.AddSingleton<IProviderFallbackRouter, ProviderFallbackRouter>();
        services.AddSingleton<IProviderResilience, ProviderResilience>();
        services.AddSingleton<SandboxedAiCliRunner>();
        services.Replace(
            ServiceDescriptor.Singleton<IAiCliRunner>(sp => new ProviderAwareAiCliRunner(
                sp.GetRequiredService<SandboxedAiCliRunner>(),
                sp.GetRequiredService<IProviderGate>(),
                sp.GetRequiredService<IProviderErrorClassifier>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<ProviderAwareAiCliRunner>>()
            ))
        );
        services.AddHostedService<ProviderStartupCheck>();
        return services;
    }

    private sealed class ProviderStartupCheck(
        ProviderPolicyRegistry policies,
        IProviderErrorClassifier classifier,
        IProviderFallbackRouter fallback
    ) : IHostedService
    {
        public Task StartAsync(CancellationToken ct)
        {
            _ = policies;
            _ = classifier;
            _ = fallback;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
