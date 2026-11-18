using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Features.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Infrastructure.Memory;

public static class MemoryServiceCollectionExtensions
{
    public static IServiceCollection AddProjectMemory(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<ProjectMemoryOptions>()
            .Bind(configuration.GetSection(ProjectMemoryOptions.SectionName))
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
                "Invalid project memory limits."
            )
            .ValidateOnStart();
        services.AddSingleton<IRepoConventionsProvider, GitRepoConventionsProvider>();
        services.AddScoped<IProjectMemoryRepository, EfProjectMemoryRepository>();
        services.AddScoped<ProjectMemoryManagement>();
        services.AddScoped<IProjectMemory, ProjectMemory>();
        services.AddScoped<IPromptContextBuilder, PromptContextBuilder>();
        services.AddScoped<IMemorySuggestionService, MemorySuggestionService>();
        return services;
    }
}
