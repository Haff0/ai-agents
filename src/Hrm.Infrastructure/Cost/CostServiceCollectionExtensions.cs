using ConnectAI.Cli.Usage;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Features.Cost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Cost;

public static class CostServiceCollectionExtensions
{
    /// <summary>
    /// Theo dõi chi phí & ngân sách (plan 007): bảng giá (<c>Pricing</c>), tuỳ chọn (<c>Cost</c>), parser usage theo CLI,
    /// bộ ghi usage lên AgentRun, cổng ngân sách và truy vấn báo cáo. Executor nhận các thành phần này qua tham số tuỳ chọn.
    /// </summary>
    public static IServiceCollection AddCostTracking(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<PricingOptions>(configuration.GetSection(PricingOptions.SectionName));
        services.Configure<CostOptions>(configuration.GetSection(CostOptions.SectionName));

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IUsageParser>(
                new CliUsageParserAdapter(new ClaudeUsageParser())
            )
        );
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IUsageParser>(
                new CliUsageParserAdapter(new CodexUsageParser())
            )
        );
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IUsageParser>(
                new CliUsageParserAdapter(new GeminiUsageParser())
            )
        );

        services.TryAddSingleton<ICostCalculator, CostCalculator>();
        services.TryAddSingleton<IRunCostRecorder, RunCostRecorder>();

        services.TryAddScoped<IBudgetStore, EfBudgetStore>();
        services.TryAddScoped<IBudgetGuard, BudgetGuard>();
        services.TryAddScoped<IDispatchCostRunner, DispatchCostRunner>();
        // Báo cáo dispatch cho DAG trên dashboard (plan 009): Worker ghi, API đọc.
        services.TryAddScoped<
            Hrm.Application.Abstractions.Dispatch.IDispatchReportStore,
            Hrm.Infrastructure.Dispatch.EfDispatchReportStore
        >();
        services.TryAddScoped<ICostReportQueries, EfCostReportQueries>();
        services.TryAddScoped<ApproveBudgetHandler>();
        services.AddCostRollups(configuration);
        services.AddCostThresholds(configuration);
        services.AddCostForecasts(configuration);
        services.AddCostAnomalies(configuration);
        services.AddCostAlerts(configuration);
        services.AddCostBrakes(configuration);
        return services;
    }
}
