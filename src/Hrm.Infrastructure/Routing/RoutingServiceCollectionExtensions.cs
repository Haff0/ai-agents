using Hrm.Application.Abstractions.Laya;
using Hrm.Application.Abstractions.Routing;
using Hrm.Infrastructure.Laya;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Routing;

public static class RoutingServiceCollectionExtensions
{
    /// <summary>Registers routing services. An ITriageModel implementation must be registered by the caller.</summary>
    public static IServiceCollection AddComplexityRouting(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<RoutingOptions>(configuration.GetSection(RoutingOptions.SectionName));
        services.AddSingleton<RuleBasedGuard>();
        services.AddSingleton<LlmComplexityTriage>();
        services.AddSingleton<IComplexityTriage>(sp =>
        {
            var routingOpts = sp.GetRequiredService<IOptions<RoutingOptions>>();
            var layaOpts = sp.GetRequiredService<IOptions<LayaOptions>>();
            IComplexityTriage llm = sp.GetRequiredService<LlmComplexityTriage>();

            // Bọc cache nếu được cấu hình (cache hit → bỏ qua cả LLM lẫn shadow)
            if (routingOpts.Value.TriageCacheMinutes > 0)
                llm = new CachingComplexityTriage(llm, routingOpts);

            // Bọc shadow mode nếu Laya được bật
            if (layaOpts.Value.Enabled)
            {
                var laya = sp.GetRequiredService<ILayaClient>();
                var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
                var logger = sp.GetRequiredService<ILogger<ShadowingComplexityTriage>>();
                return new ShadowingComplexityTriage(llm, laya, scopeFactory, logger, layaOpts);
            }

            return llm;
        });
        services.AddSingleton<ModelRouter>();
        services.AddSingleton<IModelRouter>(sp => sp.GetRequiredService<ModelRouter>());
        services.AddSingleton<Hrm.Application.Abstractions.Preview.IPreviewRouter>(sp =>
            sp.GetRequiredService<ModelRouter>()
        );
        services.AddScoped<IRoutingDecisionLog, EfRoutingDecisionLog>();
        return services;
    }
}
