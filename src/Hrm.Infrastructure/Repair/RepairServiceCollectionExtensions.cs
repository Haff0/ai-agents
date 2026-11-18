using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Features.Repair;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Infrastructure.Repair;

public static class RepairServiceCollectionExtensions
{
    public static IServiceCollection AddRepair(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<RepairPolicy>()
            .Bind(configuration.GetSection(RepairPolicy.SectionName))
            .Validate(
                p =>
                {
                    try
                    {
                        p.Validate();
                        return true;
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                },
                "Invalid Repair limits."
            )
            .ValidateOnStart();
        services.AddSingleton<IValidationFailureSummarizer, ValidationFailureSummarizer>();
        services.AddSingleton<IRepairValidator, SandboxedRepairValidator>();
        services.AddSingleton<IRepairWorkspaceInspector, RepairWorkspaceInspector>();
        services.AddScoped<IRepairHistory, EfRepairHistory>();
        services.AddScoped<IRepairLoop, RepairLoop>();
        return services;
    }
}
