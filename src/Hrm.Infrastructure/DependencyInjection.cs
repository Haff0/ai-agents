using ConnectAI.Abstractions;
using ConnectAI.DependencyInjection;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.CodeSearch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Infrastructure.Audit;
using Hrm.Infrastructure.CodeSearch;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Indexing;
using Hrm.Infrastructure.Laya;
using Hrm.Infrastructure.Leasing;
using Hrm.Infrastructure.Messaging;
using Hrm.Infrastructure.Notifications;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Hrm.Infrastructure.Repositories;
using Hrm.Infrastructure.Retention;
using Hrm.Infrastructure.Routing;
using Hrm.Infrastructure.Sandbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Thứ tự đăng ký là hành vi (decorator, Replace, PostConfigure): các nhóm dưới đây được gọi đúng theo thứ tự cũ,
    /// mỗi nhóm giữ nguyên thứ tự bên trong.
    /// </summary>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        AddPersistence(services, configuration);
        AddMultiRepo(services, configuration);
        AddPlanningFeatures(services, configuration);
        AddCodeSearchAndEmbedding(services, configuration);
        AddAiExecution(services, configuration);
        AddMessagingAndOperations(services, configuration);
        return services;
    }

    private static void AddPersistence(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");

        services.AddDbContext<AppDbContext>(
            (sp, options) =>
            {
                options.UseNpgsql(connectionString);
                // RLS (plan 015, phase 6): đặt app.tenant_id mỗi lần mở kết nối. Không làm gì khi Tenancy:RowLevelSecurity:Enabled=false.
                options.AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>());
            }
        );

        services.Configure<Hrm.Application.Features.Approvals.ApprovalOptions>(
            configuration.GetSection("Approval")
        );
        services.AddScoped<
            Hrm.Application.Features.Approvals.IApprovalService,
            Hrm.Infrastructure.Approvals.EfApprovalService
        >();
        services.AddScoped<IWorkRepository, WorkRepository>();
        services.AddTenancy(configuration);
    }

    private static void AddMultiRepo(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<Hrm.Application.Abstractions.MultiRepo.MultiRepoPolicy>()
            .Bind(configuration.GetSection("MultiRepo"))
            .ValidateOnStart();
        services.AddSingleton<
            Microsoft.Extensions.Options.IValidateOptions<Hrm.Application.Abstractions.MultiRepo.MultiRepoPolicy>,
            Hrm.Infrastructure.MultiRepo.MultiRepoPolicyValidator
        >();
        services.AddScoped<Hrm.Application.Features.MultiRepo.RepoTargetResolver>();
        services.AddScoped<Hrm.Application.Features.MultiRepo.CrossRepoContext>();
        services.AddScoped<
            Hrm.Application.Abstractions.MultiRepo.IMultiRepoAccess,
            Hrm.Infrastructure.MultiRepo.MultiRepoAccess
        >();
        services.AddScoped<Hrm.Infrastructure.MultiRepo.MultiRepoWorkspace>();
        services.AddScoped<Hrm.Infrastructure.MultiRepo.LinkedPullRequestSynchronizer>();
        services.AddScoped<
            Hrm.Application.Abstractions.MultiRepo.IMultiRepoPipeline,
            Hrm.Infrastructure.MultiRepo.MultiRepoPipeline
        >();
        services.AddSingleton<
            Hrm.Application.Abstractions.Dispatch.IIntegrationVerifier,
            Hrm.Infrastructure.Dispatch.SandboxedIntegrationVerifier
        >();
        services
            .AddHttpClient("multi-repo-github")
            .ConfigurePrimaryHttpMessageHandler(() =>
                new HttpClientHandler { AllowAutoRedirect = false }
            );
    }

    private static void AddPlanningFeatures(
        IServiceCollection services,
        IConfiguration configuration
    )
    {
        Hrm.Infrastructure.Schedules.ScheduleServiceCollectionExtensions.AddSchedules(services);
        Hrm.Infrastructure.Preview.PreviewServiceCollectionExtensions.AddPlanPreview(
            services,
            configuration
        );
        Hrm.Infrastructure.Plans.PlanRunServiceCollectionExtensions.AddPlanRuns(
            services,
            configuration
        );
        Hrm.Infrastructure.Memory.MemoryServiceCollectionExtensions.AddProjectMemory(
            services,
            configuration
        );
    }

    private static void AddCodeSearchAndEmbedding(
        IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<QdrantOptions>(configuration.GetSection(QdrantOptions.SectionName));
        services.Configure<EmbeddingOptions>(
            configuration.GetSection(EmbeddingOptions.SectionName)
        );
        services.PostConfigure<QdrantOptions>(options =>
        {
            options.Endpoint = FirstConfigured(
                configuration["QDRANT_ENDPOINT"],
                configuration["QDRANT_URL"],
                options.Endpoint
            );
            options.ApiKey = FirstConfigured(configuration["QDRANT_API_KEY"], options.ApiKey);
        });
        services.PostConfigure<EmbeddingOptions>(options =>
        {
            options.Endpoint = FirstConfigured(
                configuration["EMBEDDING_ENDPOINT"],
                options.Endpoint
            );
            options.ApiKey = FirstConfigured(
                configuration["EMBEDDING_API_KEY"],
                configuration["OPENAI_API_KEY"],
                options.ApiKey
            );
            options.Model = FirstConfigured(configuration["EMBEDDING_MODEL"], options.Model);
        });

        // Embedding (OpenAI hoặc cục bộ), kho vector phía ghi, chunker, IIndexer, lưu job (plan 010).
        services.AddCodeIndexing(configuration);
        services.AddHttpClient<ICodeSearch, QdrantCodeSearch>();
    }

    /// <summary>Prompt, AI CLI/HTTP, chi phí, sandbox, định tuyến, workspace, sửa lỗi, bảo mật, guardrail và review.</summary>
    private static void AddAiExecution(IServiceCollection services, IConfiguration configuration)
    {
        Hrm.Infrastructure.Prompts.PromptServiceCollectionExtensions.AddPromptTemplates(
            services,
            configuration
        );
        // Hook ConnectAI uses to redact prompts/output (plan 041); the Worker refuses to start without it.
        services.Replace(
            ServiceDescriptor.Singleton<
                IAiTextFilter,
                Hrm.Infrastructure.Security.HrmAiTextFilter
            >()
        );
        services.AddAiCli(configuration);
        services.AddConnectAI(configuration);
        services.AddCostTracking(configuration);
        services.AddSandbox(configuration);
        Hrm.Infrastructure.Providers.ProviderServiceCollectionExtensions.AddProviderResilience(
            services,
            configuration
        );
        services.AddLaya(configuration);
        services.AddComplexityRouting(configuration);
        services.AddSingleton<ITriageModel, CliTriageModel>();
        services.AddWorkspaceAndValidation(configuration);
        Hrm.Infrastructure.Repair.RepairServiceCollectionExtensions.AddRepair(
            services,
            configuration
        );
        Hrm.Infrastructure.Security.SecretSecurityServiceCollectionExtensions.AddSecretSecurity(
            services,
            configuration
        );
        Hrm.Infrastructure.Guardrails.GuardrailServiceCollectionExtensions.AddChangeGuardrails(
            services,
            configuration
        );
        Hrm.Infrastructure.GitHost.ProjectExecutionServiceCollectionExtensions.AddProjectExecutionPolicies(
            services,
            configuration
        );

        Hrm.Infrastructure.Reviews.ReviewServiceCollectionExtensions.AddReviewFollowUp(
            services,
            configuration
        );
    }

    private static void AddMessagingAndOperations(
        IServiceCollection services,
        IConfiguration configuration
    )
    {
        // Messaging:Provider (RabbitMq | InMemory); mặc định: có Rabbit:Host → RabbitMQ thật, ngược lại InMemory (dev/test).
        services.AddMessaging(configuration);

        // Lease/heartbeat cho WorkRequest đang chạy (mục "Worker"); reaper chỉ chạy trong Worker (AddLeaseReaper).
        services.AddWorkLeasing(configuration);

        // Thông báo gửi ra ngoài (plan 020); dispatcher nền chỉ chạy ở Worker (AddNotificationDispatcher).
        services.AddNotifications(configuration);
        Hrm.Infrastructure.Issues.IssueServiceCollectionExtensions.AddIssueIntake(services);

        // Chính sách lưu giữ dữ liệu + bộ dọn (plan 018); job nền chỉ chạy trong Worker.
        services.AddRetention(configuration);

        // Nhật ký kiểm toán chỉ-thêm (plan 025): IAuditLog + dọn theo thời hạn giữ.
        services.AddAuditLog(configuration);
        Hrm.Infrastructure.Diagnostics.RunDiagnosticsServiceCollectionExtensions.AddRunDiagnostics(
            services
        );
        Hrm.Infrastructure.Chat.ChatServiceCollectionExtensions.AddRocketChat(
            services,
            configuration
        );
    }

    private static string FirstConfigured(params string?[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
    }
}
