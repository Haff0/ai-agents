using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox.Bubblewrap;
using Hrm.Infrastructure.Sandbox.Docker;
using Hrm.Infrastructure.Sandbox.JobObject;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Sandbox;

public static class SandboxServiceCollectionExtensions
{
    /// <summary>
    /// Đăng ký các backend sandbox và thay <see cref="IAiCliRunner"/> bằng <see cref="SandboxedAiCliRunner"/>
    /// (mọi run CLI đều đi qua sandbox). Gọi sau <c>AddAiCli</c>.
    /// Host nên đăng ký trước <see cref="ISandboxEnvironment"/> theo IHostEnvironment thật; mặc định đọc DOTNET_ENVIRONMENT.
    /// </summary>
    public static IServiceCollection AddSandbox(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<SandboxOptions>(configuration.GetSection(SandboxOptions.SectionName));
        services.TryAddSingleton<ISandboxEnvironment>(_ =>
            SandboxEnvironment.FromProcessEnvironment()
        );

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISandboxBackend, NoSandboxBackend>());

        services.TryAddSingleton<IDockerCli, DockerCli>();
        services.TryAddSingleton<IDockerEgress, DockerEgress>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<ISandboxBackend, DockerSandboxBackend>()
        );
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<ISandboxBackend, BubblewrapSandboxBackend>()
        );
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<ISandboxBackend, JobObjectSandboxBackend>()
        );

        services.TryAddSingleton<SandboxBackendSelector>();
        services.TryAddSingleton<ICliProbe, SandboxCliProbe>();
        services.TryAddSingleton<SandboxReaper>();
        services.TryAddSingleton<SandboxStartupGuard>();
        services.Replace(ServiceDescriptor.Singleton<IAiCliRunner, SandboxedAiCliRunner>());
        return services;
    }
}
