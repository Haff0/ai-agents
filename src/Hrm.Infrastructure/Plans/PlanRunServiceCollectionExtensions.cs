using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Features.Plans;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Plans;

public static class PlanRunServiceCollectionExtensions
{
    /// <summary>
    /// Đăng ký chia việc và quản lý PlanRun (plan 055). Tinh chỉnh bằng LLM tắt mặc định: chỉ gọi mô hình khi
    /// <c>PlanRuns:Refine:Enabled</c> bật và có kết nối HTTP khai báo rõ.
    /// </summary>
    public static IServiceCollection AddPlanRuns(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<DagRefineOptions>(
            configuration.GetSection(DagRefineOptions.SectionName)
        );
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IPlanFileReader, GitPlanFileReader>();
        services.AddScoped<IPlanSource, PlanSource>();
        services.AddSingleton<RuleBasedDecomposer>();
        services.AddScoped<IDagRefinerModel, HttpDagRefinerModel>();
        services.AddScoped<LlmDecomposerRefiner>();
        services.AddScoped<PlanEstimator>();
        services.AddScoped<IPlanRunService, EfPlanRunService>();
        services.AddScoped<IPlanRunControl, EfPlanRunControl>();
        services.AddScoped<PlanReplanner>();
        services.AddScoped<IRetentionTarget, PlanRunRetentionTarget>();
        services.Configure<PlanRunWorkerOptions>(
            configuration.GetSection(PlanRunWorkerOptions.SectionName)
        );
        services.AddSingleton<PlanRunExecutor>();
        return services;
    }
}
