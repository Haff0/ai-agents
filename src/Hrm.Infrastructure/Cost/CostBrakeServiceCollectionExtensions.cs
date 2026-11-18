using Hrm.Application.Abstractions.Cost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

public static class CostBrakeServiceCollectionExtensions
{
    public static IServiceCollection AddCostBrakes(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<CostBrakeOptions>()
            .Bind(configuration.GetSection(CostBrakeOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<
                IValidateOptions<CostBrakeOptions>,
                CostBrakeOptionsValidator
            >()
        );
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<EfCostBrakeService>();
        services.TryAddScoped<ICostBrakeService>(sp => sp.GetRequiredService<EfCostBrakeService>());
        services.TryAddScoped<ICostBrakeGate>(sp => sp.GetRequiredService<EfCostBrakeService>());
        return services;
    }
}

public sealed class CostBrakeOptionsValidator : IValidateOptions<CostBrakeOptions>
{
    public ValidateOptionsResult Validate(string? name, CostBrakeOptions options)
    {
        var errors = options.Validate();
        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }
}
