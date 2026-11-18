using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Features.Prompts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hrm.Infrastructure.Prompts;

public static class PromptServiceCollectionExtensions
{
    public static IServiceCollection AddPromptTemplates(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<PromptOptions>(configuration.GetSection(PromptOptions.SectionName));
        services.AddSingleton<IPromptTemplateProvider, FilePromptTemplateProvider>();
        services.AddSingleton<IPromptRenderer, PromptRenderer>();
        services.AddSingleton<IAgentPrompts, AgentPrompts>();
        services.AddHostedService<PromptStartupCheck>();
        return services;
    }

    private sealed class PromptStartupCheck(IPromptTemplateProvider templates) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _ = templates;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
