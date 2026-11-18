using Hrm.Application.Abstractions.Guardrails;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Guardrails;

public static class GuardrailServiceCollectionExtensions
{
    public static IServiceCollection AddChangeGuardrails(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<ChangePolicy>()
            .Bind(configuration.GetSection(ChangePolicy.SectionName))
            .Validate(p =>
            {
                ChangePolicyEvaluator.Validate(p);
                return true;
            })
            .ValidateOnStart();
        services.TryAddSingleton<IChangePolicyEvaluator, ChangePolicyEvaluator>();
        services.TryAddSingleton<IWorkspaceChangeGuard, WorkspaceChangeGuard>();
        return services;
    }
}
