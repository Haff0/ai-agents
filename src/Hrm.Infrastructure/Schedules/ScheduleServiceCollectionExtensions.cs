using Hrm.Application.Abstractions.Schedules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Schedules;

public static class ScheduleServiceCollectionExtensions
{
    public static IServiceCollection AddSchedules(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IScheduleEvaluator, CronScheduleEvaluator>();
        services.AddScoped<IScheduleStore, EfScheduleStore>();
        return services;
    }
}
