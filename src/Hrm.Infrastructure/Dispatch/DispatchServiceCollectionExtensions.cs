using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Features.Dispatch;
using Hrm.Infrastructure.GitHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Infrastructure.Dispatch;

public static class DispatchServiceCollectionExtensions
{
    /// <summary>
    /// Đăng ký điều phối nhiều AI CLI (plan 003): scheduler, executor theo package, reviewer, hợp nhất nhánh và kiểm chứng
    /// trong sandbox. Cần <c>AddInfrastructure</c> (router, runner, provisioner, validator, sandbox) đã được gọi trước.
    /// Không đăng ký hosted service nào: điều phối là một lệnh chạy một lần (xem <c>hrm-worker dispatch</c>).
    /// </summary>
    public static IServiceCollection AddDispatch(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<DispatchOptions>(configuration.GetSection(DispatchOptions.SectionName));
        services
            .AddOptions<Hrm.Application.Abstractions.Candidates.CandidatePolicy>()
            .Bind(
                configuration.GetSection(
                    Hrm.Application.Abstractions.Candidates.CandidatePolicy.SectionName
                )
            )
            .Validate(
                p =>
                {
                    try
                    {
                        p.Validate();
                        return true;
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                },
                "Invalid candidate policy."
            )
            .ValidateOnStart();
        services.AddSingleton<Hrm.Application.Features.Candidates.CandidateCapacity>();
        services.AddSingleton<
            Hrm.Application.Abstractions.Candidates.ICandidateScorer,
            Hrm.Application.Features.Candidates.CandidateScorer
        >();
        services.AddSingleton<
            Hrm.Application.Abstractions.Candidates.ICandidateWorkspaceCleaner,
            CandidateWorkspaceCleaner
        >();
        services.AddScoped<
            Hrm.Application.Abstractions.Candidates.ICandidateHistory,
            EfCandidateHistory
        >();
        services.AddScoped<
            Hrm.Application.Abstractions.Candidates.ICandidateGroupBudget,
            Hrm.Infrastructure.Cost.CandidateGroupBudget
        >();
        services.AddScoped<Hrm.Application.Features.Candidates.CandidateScheduler>();
        services.AddScoped<Hrm.Application.Features.Candidates.CandidateCoordinator>();

        services.AddSingleton<IWorkspaceGit, GitWorkspaceGit>();
        services.AddSingleton<IIntegrationVerifier, SandboxedIntegrationVerifier>();
        services.AddSingleton<IBranchIntegrator, GitBranchIntegrator>();
        services.AddHttpClient<IGitHost, GitHubHost>();

        services.AddScoped<IPackageReviewer, CliPackageReviewer>();
        services.AddScoped<IPackageExecutor, PackageExecutor>();
        services.AddScoped<PackageScheduler>();
        services.AddScoped<PlanDispatcher>();
        // Engine chạy PlanRun bền vững bọc đúng PlanDispatcher này (plan 055); chỉ Worker gọi AddDispatch.
        services.AddScoped<
            Hrm.Application.Abstractions.Plans.IPlanRunEngine,
            Hrm.Infrastructure.Plans.DispatchPlanRunEngine
        >();
        return services;
    }
}
