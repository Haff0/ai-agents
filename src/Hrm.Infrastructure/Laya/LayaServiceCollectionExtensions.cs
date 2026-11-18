using Hrm.Application.Abstractions.Laya;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Infrastructure.Laya;

public static class LayaServiceCollectionExtensions
{
    public static IServiceCollection AddLaya(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LayaOptions>(configuration.GetSection(LayaOptions.SectionName));
        services.AddHttpClient<ILayaClient, LayaHttpClient>();
        services.AddScoped<ILayaShadowLogger, EfLayaShadowLogger>();
        return services;
    }
}
