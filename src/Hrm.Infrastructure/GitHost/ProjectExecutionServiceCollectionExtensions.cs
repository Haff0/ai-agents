using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Features.Dispatch;
using Hrm.Infrastructure.Dispatch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.GitHost;

public static class ProjectExecutionServiceCollectionExtensions
{
    public static IServiceCollection AddProjectExecutionPolicies(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.TryAddSingleton<IConfiguration>(configuration);
        services.Configure<DispatchOptions>(configuration.GetSection(DispatchOptions.SectionName));
        services.TryAddSingleton<IWorkspaceGit, GitWorkspaceGit>();
        services.TryAddScoped<IPackageReviewer, CliPackageReviewer>();
        services
            .AddHttpClient<GitHubHost>()
            .ConfigurePrimaryHttpMessageHandler(() =>
                new HttpClientHandler { AllowAutoRedirect = false }
            );
        services.AddTransient<GitHostRegistration>(sp =>
            new("github", sp.GetRequiredService<GitHubHost>())
        );
        services.TryAddScoped<IProjectGitHostResolver, ProjectGitHostResolver>();
        services.TryAddScoped<IReviewedDiffWorkspace, ReviewedDiffWorkspace>();
        services.TryAddScoped<IWorkRequestPublisher, ReviewedWorkRequestPublisher>();
        return services;
    }
}
