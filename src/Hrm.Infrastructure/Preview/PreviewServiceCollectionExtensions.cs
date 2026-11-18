using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Features.Preview;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Preview;

public static class PreviewServiceCollectionExtensions
{
    public static IServiceCollection AddPlanPreview(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<PreviewOptions>()
            .Bind(configuration.GetSection(PreviewOptions.SectionName))
            .Validate(
                o =>
                {
                    try
                    {
                        o.Validate();
                        return true;
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                },
                "Invalid preview limits."
            )
            .ValidateOnStart();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddScoped<IPlanPreviewStore, EfPlanPreviewStore>();
        services.AddScoped<IPreviewPlanner, PreviewPlanner>();
        services.AddScoped<IPreviewBudgetReader, PreviewBudgetReader>();
        services.AddScoped<IPlanPreviewService, PlanPreviewService>();
        return services;
    }
}
