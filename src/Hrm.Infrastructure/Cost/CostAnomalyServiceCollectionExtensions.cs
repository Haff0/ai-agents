using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

public static class CostAnomalyServiceCollectionExtensions
{
    public static IServiceCollection AddCostAnomalies(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<CostAnomalyOptions>()
            .Bind(configuration.GetSection(CostAnomalyOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<
                IValidateOptions<CostAnomalyOptions>,
                CostAnomalyOptionsValidator
            >()
        );
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped(sp => new CostAnomalyTenantSession(
            sp.GetRequiredService<AppDbContext>(),
            sp.GetRequiredService<ITenantContext>()
        ));
        services.TryAddSingleton(sp => new CostAnomalyRuntime(
            sp.GetRequiredService<IOptions<CostAnomalyOptions>>().Value,
            sp.GetRequiredService<TimeProvider>()
        ));
        services.TryAddScoped<CostAnomalySnapshotReader>();
        services.TryAddScoped<ICostAnomalyService, EfCostAnomalyService>();
        return services;
    }
}

public sealed class CostAnomalyOptionsValidator : IValidateOptions<CostAnomalyOptions>
{
    public ValidateOptionsResult Validate(string? name, CostAnomalyOptions options)
    {
        var errors = options.Validate();
        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }
}
