using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Security;

public static class SecretSecurityServiceCollectionExtensions
{
    public static IServiceCollection AddSecretSecurity(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<SecretScanOptions>(
            configuration.GetSection(SecretScanOptions.SectionName)
        );
        services.TryAddSingleton<ISecretScanner, RegexSecretScanner>();
        services.TryAddSingleton<IOutputRedactor, DefaultOutputRedactor>();
        services.TryAddSingleton<ISensitivePathFilter, SensitivePathFilter>();
        services.TryAddSingleton<IWorkspaceSecretGuard, WorkspaceSecretGuard>();
        return services;
    }
}
