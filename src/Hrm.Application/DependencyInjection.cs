using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton<
            Features.Approvals.IApprovalPolicy,
            Features.Approvals.ApprovalPolicy
        >();
        services.AddScoped<CreateWorkRequestHandler>();
        services.AddScoped<Features.Schedules.ScheduleManagement>();
        services.AddScoped<Features.Preview.CostEstimator>();
        services.AddScoped<GetWorkRequestHandler>();
        services.AddScoped<Features.WorkRequests.Lifecycle.ListWorkRequestsHandler>();
        services.AddScoped<Features.WorkRequests.Lifecycle.CancelWorkRequestHandler>();
        services.AddScoped<Features.WorkRequests.Lifecycle.RetryWorkRequestHandler>();
        services.AddScoped<Features.WorkRequests.Lifecycle.DeadLetterAdminHandler>();

        services.AddScoped<Features.WorkRequests.Lifecycle.ListProjectWorkRequestsHandler>();

        // Đa tenant / project (plan 015)
        services.AddScoped<Features.Projects.IProjectAccess, Features.Projects.ProjectAccess>();
        services.AddScoped<Features.Projects.ProjectManagement>();
        services.AddScoped<Features.Projects.ProjectSettingsService>();
        services.AddScoped<
            Features.Projects.IProjectPolicyProvider,
            Features.Projects.ProjectPolicyProvider
        >();
        services.AddScoped<Features.Projects.IProjectQuota, Features.Projects.ProjectQuota>();
        services.AddScoped<Features.Projects.IRunAdmission, Features.Projects.RunAdmission>();

        // Thông báo gửi ra ngoài (plan 020)
        services.AddScoped<Features.Notifications.NotificationSubscriptionService>();

        // Lập chỉ mục mã nguồn & ngữ cảnh cho prompt (plan 010)
        services.AddScoped<Features.Indexing.IndexJobService>();
        services.AddScoped<Features.Indexing.IndexJobRunner>();
        services.AddScoped<Features.Indexing.IndexRefresher>();
        services.AddScoped<
            Abstractions.Indexing.IContextBuilder,
            Features.Indexing.ContextBuilder
        >();
        services.AddScoped<Features.WorkRequests.Execution.CliWorkRequestExecutor>();

        services.AddSingleton<Features.WorkRequests.Lifecycle.RunCancellationRegistry>();
        services.AddScoped<Features.WorkRequests.Lifecycle.RunWorkRequestHandler>();
        services.AddScoped<Features.WorkRequests.Lifecycle.HandleCancelRequestedHandler>();

        return services;
    }
}
