using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

public static class CostForecastServiceCollectionExtensions
{
    public static IServiceCollection AddCostForecasts(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<CostForecastOptions>()
            .Bind(configuration.GetSection(CostForecastOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<
                IValidateOptions<CostForecastOptions>,
                CostForecastOptionsValidator
            >()
        );
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped(sp => new CostForecastTenantSession(
            sp.GetRequiredService<AppDbContext>(),
            sp.GetRequiredService<ITenantContext>()
        ));
        services.TryAddSingleton(sp => new CostForecastRuntime(
            sp.GetRequiredService<IOptions<CostForecastOptions>>().Value,
            sp.GetRequiredService<TimeProvider>()
        ));
        services.TryAddScoped<CostForecastSnapshotReader>();
        services.TryAddScoped<ICostForecastService, EfCostForecastService>();
        return services;
    }
}

public sealed class CostForecastOptionsValidator : IValidateOptions<CostForecastOptions>
{
    public ValidateOptionsResult Validate(string? name, CostForecastOptions options)
    {
        var errors = options.Validate();
        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }
}
