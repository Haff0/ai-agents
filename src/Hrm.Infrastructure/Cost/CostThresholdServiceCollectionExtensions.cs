using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Notifications;
using Hrm.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

public static class CostThresholdServiceCollectionExtensions
{
    public static IServiceCollection AddCostThresholds(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<CostThresholdOptions>()
            .Bind(configuration.GetSection(CostThresholdOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<
                IValidateOptions<CostThresholdOptions>,
                CostThresholdOptionsValidator
            >()
        );
        services.TryAddSingleton(TimeProvider.System);
        RegisterRuntime(services);
        services.TryAddScoped<ICostThresholdEvaluator, EfCostThresholdEvaluator>();
        services.TryAddScoped<CostAlertNotificationAuthorization>();
        return services;
    }

    private static void RegisterRuntime(IServiceCollection services)
    {
        services.TryAddScoped(sp => new CostThresholdTenantSession(
            sp.GetRequiredService<AppDbContext>(),
            sp.GetRequiredService<ITenantContext>()
        ));
        services.TryAddSingleton(sp => new CostThresholdRuntime(
            sp.GetRequiredService<IOptions<CostThresholdOptions>>().Value,
            sp.GetRequiredService<NotificationOptions>(),
            sp.GetRequiredService<TimeProvider>()
        ));
    }
}

public sealed class CostThresholdOptionsValidator : IValidateOptions<CostThresholdOptions>
{
    public ValidateOptionsResult Validate(string? name, CostThresholdOptions options)
    {
        var errors = options.Validate();
        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }
}
