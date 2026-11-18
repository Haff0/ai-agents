using Hrm.Application;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Leasing;
using Hrm.Infrastructure.Notifications;
using Hrm.Infrastructure.Observability;
using Hrm.Infrastructure.Persistence;
using Hrm.Worker;
using Hrm.Worker.Agents;
using Hrm.Worker.Consumers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Metrics;

// Công cụ rebuild chỉ dựng DB/tenant services, không normal Host hoặc gọi AI.
if (Hrm.Worker.CostRollupCommand.IsRequested(args))
{
    Environment.ExitCode = await Hrm.Worker.CostRollupCommand.RunAsync(args);
    return;
}

// `hrm-worker dispatch ...`: Engineering Director chạy một plan một lần rồi thoát (plan 003), không nhận job từ hàng đợi.
if (Hrm.Worker.Dispatch.DispatchCommand.IsRequested(args))
{
    Environment.ExitCode = await Hrm.Worker.Dispatch.DispatchCommand.RunAsync(args);
    return;
}

try
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddHrmObservability(builder.Configuration, "Hrm.Worker");
    if (builder.Configuration.GetValue<bool>("Observability:WorkerPrometheusEnabled"))
        builder
            .Services.AddOpenTelemetry()
            .WithMetrics(m =>
                m.AddPrometheusHttpListener(o =>
                {
                    o.Host = "127.0.0.1";
                    o.Port = 9464;
                })
            );

    // Sandbox (plan 012): môi trường thật của host để từ chối NoSandbox ở production
    builder.Services.AddSingleton<Hrm.Infrastructure.Sandbox.ISandboxEnvironment>(
        new Hrm.Infrastructure.Sandbox.SandboxEnvironment(builder.Environment.EnvironmentName)
    );

    // Register Clean Architecture Layers
    builder.Services.AddInfrastructure(builder.Configuration);
    builder.Services.AddApplication();

    // Planner (plan 041): a mandatory named connection (AiConnections:<name>); there is no default provider.
    builder.Services.Configure<Hrm.Worker.Agents.PlannerOptions>(
        builder.Configuration.GetSection(Hrm.Worker.Agents.PlannerOptions.SectionName)
    );

    // Worker: số run đồng thời (= prefetch) và thời gian chờ khi tắt (mục "Worker")
    var workerOptions = new WorkerOptions();
    builder.Configuration.GetSection(WorkerOptions.SectionName).Bind(workerOptions);
    builder.Services.AddSingleton(workerOptions);
    // Host phải cho phép đủ thời gian để consumer chờ run đang chạy (mặc định chỉ 30s).
    builder.Services.Configure<HostOptions>(o =>
        o.ShutdownTimeout = workerOptions.ShutdownGrace + TimeSpan.FromSeconds(45)
    );

    // Register Worker Consumer
    // Phải đứng trước consumer: không có sandbox hợp lệ thì Worker không khởi động (plan 012)
    builder.Services.AddHostedService<Hrm.Worker.AiTextFilterStartupCheck>();
    builder.Services.AddHostedService<Hrm.Worker.PlannerStartupCheck>();
    builder.Services.AddHostedService<Hrm.Worker.SandboxStartupCheck>();
    builder.Services.AddHostedService<Hrm.Worker.SandboxReaperService>();
    builder.Services.AddSingleton<RabbitConnectionFactory>();
    builder.Services.AddSingleton<Hrm.Worker.WorkerStatus>();
    builder.Services.AddSingleton<WorkMessageProcessor>();
    // Preflight PHẢI đứng trước consumer: host khởi động hosted service tuần tự theo thứ tự đăng ký.
    builder.Services.AddHostedService<Hrm.Worker.CliPreflightService>();
    builder.Services.AddHostedService<RabbitEventConsumer>();
    builder.Services.AddHostedService<Hrm.Worker.WorkerHeartbeat>();
    builder.Services.AddSingleton<Hrm.Infrastructure.Observability.SystemMetricsSampler>();
    builder.Services.AddHostedService<Hrm.Worker.WorkerHealthServer>(); // /health cho dashboard của API
    builder.Services.AddHostedService<Hrm.Worker.WorkspaceJanitor>();
    // Dọn dữ liệu quá hạn theo chính sách Retention (plan 018); nhiều Worker vẫn an toàn nhờ advisory lock.
    builder.Services.AddHostedService<Hrm.Worker.RetentionCleanupService>();
    builder.Services.AddHostedService<Hrm.Worker.ApprovalExpiryService>();
    Hrm.Infrastructure.Dispatch.DispatchServiceCollectionExtensions.AddDispatch(
        builder.Services,
        builder.Configuration
    );
    builder.Services.AddHostedService<Hrm.Worker.PlanRunHostedService>();
    builder.Services.AddHostedService<Hrm.Infrastructure.MultiRepo.MultiRepoHostedService>();
    builder.Services.AddHostedService<Hrm.Worker.ScheduleHostedService>();
    builder.Services.AddHostedService<Hrm.Worker.CostRollupHostedService>();
    builder.Services.AddSingleton(sp => new Hrm.Worker.CostThresholdWorkerRuntime(
        sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Hrm.Application.Abstractions.Cost.CostThresholdOptions>>().Value,
        sp.GetRequiredService<TimeProvider>()
    ));
    builder.Services.AddHostedService<Hrm.Worker.CostThresholdHostedService>();
    builder.Services.AddSingleton(sp => new Hrm.Worker.CostForecastWorkerRuntime(
        sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Hrm.Application.Abstractions.Cost.CostForecastOptions>>().Value,
        sp.GetRequiredService<TimeProvider>()
    ));
    builder.Services.AddHostedService<Hrm.Worker.CostForecastHostedService>();
    builder.Services.AddSingleton(sp => new Hrm.Worker.CostAnomalyWorkerRuntime(
        sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Hrm.Application.Abstractions.Cost.CostAnomalyOptions>>().Value,
        sp.GetRequiredService<TimeProvider>()
    ));
    builder.Services.AddHostedService<Hrm.Worker.CostAnomalyHostedService>();
    builder.Services.AddHostedService<Hrm.Worker.RocketChatHostedService>();
    builder.Services.AddHostedService<Hrm.Worker.SlackSocketHostedService>();
    builder.Services.AddHostedService<Hrm.Worker.ChatRetentionHostedService>();
    builder.Services.AddHostedService<Hrm.Worker.AuditRetentionService>();
    // Thu hồi WorkRequest mồ côi (Worker khác chết giữa chừng); nhiều Worker cùng chạy vẫn an toàn (plan 013).
    builder.Services.AddLeaseReaper();
    // Gửi thông báo/webhook ra ngoài (plan 020): đọc hàng NotificationDeliveries, ký HMAC, retry/dead-letter.
    builder.Services.AddNotificationDispatcher();
    Hrm.Infrastructure.Issues.IssueServiceCollectionExtensions.AddIssueIntakeDispatcher(
        builder.Services
    );

    Hrm.Infrastructure.Reviews.ReviewServiceCollectionExtensions.AddReviewFollowUpWorker(
        builder.Services
    );

    // Register Agents
    builder.Services.AddScoped<IPlannerAgent, PlannerAgent>();
    builder.Services.AddScoped<IManagerAgent, ManagerAgent>();
    builder.Services.AddScoped<IWorkExecutionPipeline, PlannerManagerPipeline>();

    var host = builder.Build();

    // Dev: Database:AutoMigrate=true áp migration khi khởi động (mặc định tắt, Production bị từ chối).
    // Môi trường thật dùng service `hrm-migrate` (plan 016); khi bật, chỉ nên bật ở Api để tránh hai tiến trình cùng migrate.
    await host.Services.ApplyAutoMigrationsIfEnabledAsync(builder.Environment.EnvironmentName);

    var logger = host.Services.GetRequiredService<ILogger<Program>>();
    logger.LogInformation("Hrm.Worker is starting");

    await host.RunAsync();
}
catch (Exception ex)
{
    Console.WriteLine(ex.Message);
    Environment.ExitCode = 1; // lỗi khởi động (ví dụ sandbox không hợp lệ ở production) phải ra mã thoát khác 0
}
