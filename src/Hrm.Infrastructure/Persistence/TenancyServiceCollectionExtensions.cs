using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Infrastructure.Persistence;

public static class TenancyServiceCollectionExtensions
{
    /// <summary>
    /// Đăng ký đa tenant. ITenantContext theo scope mặc định rỗng (không tenant → mọi truy vấn trả rỗng, fail-closed)
    /// cho tới khi middleware API hoặc consumer Worker gán tenant.
    /// </summary>
    public static IServiceCollection AddTenancy(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<TenancyOptions>(configuration.GetSection(TenancyOptions.SectionName));

        services.AddScoped<AmbientTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<AmbientTenantContext>());
        services.AddScoped<ITenantContextAccessor>(sp =>
            sp.GetRequiredService<AmbientTenantContext>()
        );

        services.AddScoped<Rls.TenantSessionInterceptor>();
        services.AddSingleton<TenantProvisioningCache>();
        services.AddScoped<ITenantProvisioner, TenantProvisioner>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IWorkRequestQueries, WorkRequestQueries>();
        return services;
    }
}
