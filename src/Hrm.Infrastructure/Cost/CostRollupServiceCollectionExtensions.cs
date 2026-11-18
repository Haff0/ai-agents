using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Retention;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

public static class CostRollupServiceCollectionExtensions
{
    public static IServiceCollection AddCostRollups(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<CostRollupOptions>()
            .Bind(configuration.GetSection(CostRollupOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<
                IValidateOptions<CostRollupOptions>,
                CostRollupOptionsValidator
            >()
        );
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<ICostRollupBuilder, RollupBuilder>();
        return services;
    }
}

public sealed class CostRollupOptionsValidator(IOptions<RetentionOptions> retention)
    : IValidateOptions<CostRollupOptions>
{
    public ValidateOptionsResult Validate(string? name, CostRollupOptions options)
    {
        var errors = options.Validate(retention.Value);
        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }
}
