using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Validation;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Infrastructure;

public static class WorkspaceServiceCollectionExtensions
{
    public static IServiceCollection AddWorkspaceAndValidation(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<WorkspaceOptions>(
            configuration.GetSection(WorkspaceOptions.SectionName)
        );
        services.AddSingleton<IWorkspaceProvisioner, GitWorkspaceProvisioner>();
        services.AddSingleton<WorkspaceSweeper>();
        services.AddSingleton<WorkspaceQuota>();
        services.AddScoped<IWorkspaceActivity, WorkspaceActivity>();
        services.AddSingleton<IRunResultValidator, RunResultValidator>();
        return services;
    }
}
