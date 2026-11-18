using Hrm.Application.Abstractions.Cost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

public static class CostAlertServiceCollectionExtensions
{
    public static IServiceCollection AddCostAlerts(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<CostAlertOptions>()
            .Bind(configuration.GetSection(CostAlertOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<
                IValidateOptions<CostAlertOptions>,
                CostAlertOptionsValidator
            >()
        );
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<ICostAlertService, EfCostAlertService>();
        return services;
    }
}

public sealed class CostAlertOptionsValidator : IValidateOptions<CostAlertOptions>
{
    public ValidateOptionsResult Validate(string? name, CostAlertOptions options)
    {
        var errors = options.Validate();
        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }
}
