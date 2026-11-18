using System.Threading.RateLimiting;
using Hrm.Api.Health;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Hrm.Api.Auth;

public static class HardeningExtensions
{
    public static IServiceCollection AddApiHardening(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<RateLimitSettings>()
            .Bind(configuration.GetSection("RateLimit"))
            .ValidateOnStart();
        services.TryAddSingleton<BearerRequestClassifier>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<
                IValidateOptions<RateLimitSettings>,
                RateLimitSettingsValidator
            >()
        );
        services.TryAddSingleton(sp => new BearerRateLimitState(
            sp.GetRequiredService<BearerRequestClassifier>().IsRegistered
                ? sp.GetRequiredService<IOptions<RateLimitSettings>>().Value
                : new RateLimitSettings(),
            sp.GetRequiredService<TimeProvider>()
        ));

        services.AddRateLimiter(ConfigureRateLimiter);

        services.AddProblemDetails();
        AddHealth(services);

        services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(o =>
            o.Limits.MaxRequestBodySize = 1_000_000
        );

        return services;
    }

    private static void ConfigureRateLimiter(RateLimiterOptions o)
    {
        o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        AddIpPolicy(o, "issue-webhooks", "issue-ip:", 120);
        AddIpPolicy(o, "chat-events", "chat-ip:", 600);
        o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(GlobalPartition);
        o.OnRejected = async (ctx, _) =>
        {
            if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
                ctx.HttpContext.Response.Headers.RetryAfter = ((int)retry.TotalSeconds).ToString();
            await Hrm.Api.Contract.ProblemContract.WriteAsync(
                ctx.HttpContext,
                StatusCodes.Status429TooManyRequests
            );
        };
    }

    /// <summary>Policy giới hạn theo IP nguồn, cửa sổ cố định 1 phút, không xếp hàng.</summary>
    private static void AddIpPolicy(
        RateLimiterOptions o,
        string policy,
        string partitionPrefix,
        int permitPerMinute
    ) =>
        o.AddPolicy(
            policy,
            context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionPrefix + context.Connection.RemoteIpAddress,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permitPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }
                )
        );

    /// <summary>Health không giới hạn; Bearer đã có giới hạn riêng; còn lại theo API key (băm) hoặc IP.</summary>
    private static RateLimitPartition<string> GlobalPartition(HttpContext ctx)
    {
        if (ctx.Request.Path.StartsWithSegments("/health"))
            return RateLimitPartition.GetNoLimiter("health");

        if (ctx.RequestServices.GetRequiredService<BearerRequestClassifier>().IsBearerSelected(ctx))
            return RateLimitPartition.GetNoLimiter("bearer-prelimited");

        var key = ctx.Request.Headers[ApiKeyAuthenticationHandler.HeaderName].ToString();
        var partition = string.IsNullOrEmpty(key)
            ? "ip:" + ctx.Connection.RemoteIpAddress
            : "key:"
                + Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(key)
                    )
                );

        return RateLimitPartition.GetFixedWindowLimiter(
            partition,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = ctx
                    .RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<RateLimitSettings>>()
                    .Value.PermitPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        );
    }

    // Readiness theo phụ thuộc (plan 018): mỗi check có thời hạn ngắn (Health:CheckTimeoutSeconds, mặc định 3s) để
    // /health/ready trả lời nhanh khi phụ thuộc treo thay vì kéo dài tới timeout kết nối. Postgres và RabbitMQ bắt buộc
    // (lỗi → 503); Qdrant tuỳ chọn: chỉ Degraded (vẫn 200) trừ khi Health:RequireQdrant=true.
    // Đọc cấu hình LAZY (lúc dựng options) để mọi nguồn cấu hình thêm sau này (host, test) đều có hiệu lực.
    private static void AddHealth(IServiceCollection services)
    {
        services.AddHealthChecks();
        services.AddSingleton<WorkerHealthClient>();
        services.AddSingleton<LayaHealthCheck>();
        services.AddSingleton<Hrm.Infrastructure.Observability.SystemMetricsSampler>();
        services
            .AddOptions<HealthCheckServiceOptions>()
            .Configure<IConfiguration>(RegisterHealthChecks);
    }

    private static void RegisterHealthChecks(
        HealthCheckServiceOptions options,
        IConfiguration config
    )
    {
        var timeout = TimeSpan.FromSeconds(
            Math.Clamp(config.GetValue("Health:CheckTimeoutSeconds", 3), 1, 30)
        );
        var qdrantFailure = config.GetValue("Health:RequireQdrant", false)
            ? HealthStatus.Unhealthy
            : HealthStatus.Degraded;
        // Nhóm hiển thị trên dashboard (HealthResponseWriter lấy từ thẻ này).
        var external = new[] { "ready", "external" };
        var ai = new[] { "ready", "ai" };
        var worker = new[] { "ready", "worker" };
        var providers = config
            .GetSection("AiCli:Providers")
            .GetChildren()
            .Select(c => c.Key)
            .ToArray();

        void Add(
            string name,
            Func<IServiceProvider, IHealthCheck> factory,
            HealthStatus failure,
            string[] tags
        ) =>
            options.Registrations.Add(
                new HealthCheckRegistration(name, factory, failure, tags, timeout)
            );

        Add("postgres", Create<PostgresHealthCheck>, HealthStatus.Unhealthy, external);
        Add("qdrant", Create<QdrantHealthCheck>, qdrantFailure, external);
        Add("rabbitmq", Create<RabbitMqHealthCheck>, HealthStatus.Unhealthy, external);
        Add("redis", Create<RedisHealthCheck>, HealthStatus.Degraded, external);
        Add(
            "laya",
            sp => sp.GetRequiredService<LayaHealthCheck>(),
            HealthStatus.Degraded,
            external
        );
        // AI CLI (claude/codex/gemini/...): mỗi provider trong AiCli:Providers một check, tuỳ chọn ⇒ lỗi chỉ Degraded.
        foreach (var name in providers)
            Add(
                "ai-" + name.ToLowerInvariant(),
                sp => new AiCliHealthCheck(
                    name,
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<ConnectAI.Cli.AiCliOptions>>()
                ),
                HealthStatus.Degraded,
                ai
            );

        // Worker (tiến trình riêng): sống/đang nhận job + AI CLI theo preflight của Worker. Tuỳ chọn ⇒ lỗi chỉ Degraded.
        Add("worker", Create<WorkerHealthCheck>, HealthStatus.Degraded, worker);
        foreach (var name in providers)
            Add(
                "worker-ai-" + name.ToLowerInvariant(),
                sp => new WorkerAiCliHealthCheck(name, sp.GetRequiredService<WorkerHealthClient>()),
                HealthStatus.Degraded,
                ai
            );
    }

    private static IHealthCheck Create<T>(IServiceProvider sp)
        where T : class, IHealthCheck => ActivatorUtilities.GetServiceOrCreateInstance<T>(sp);

    public static void MapApiHealth(this WebApplication app)
    {
        // live: chỉ cho biết tiến trình còn trả lời (không chạy check phụ thuộc nào); ready: kiểm các phụ thuộc gắn thẻ "ready".
        app.MapHealthChecks(
                "/health/live",
                new HealthCheckOptions
                {
                    Predicate = _ => false,
                    ResponseWriter = HealthResponseWriter.WriteAsync,
                }
            )
            .AllowAnonymous();
        app.MapHealthChecks(
                "/health/ready",
                new HealthCheckOptions
                {
                    Predicate = r => r.Tags.Contains("ready"),
                    ResponseWriter = HealthResponseWriter.WriteAsync,
                }
            )
            .AllowAnonymous();
        // Tài nguyên máy (CPU/RAM/mạng/đĩa) của API và Worker cho trang /ui/system.html. Chỉ số đo, không có tên máy/đường dẫn;
        // cần scope metrics:read như /metrics (plan 049, Phase 1).
        app.MapGet(
                "/health/system",
                async (
                    Hrm.Infrastructure.Observability.SystemMetricsSampler sampler,
                    WorkerHealthClient worker,
                    CancellationToken ct
                ) =>
                {
                    var w = await worker.GetAsync(ct, TimeSpan.FromSeconds(1));
                    return Results.Json(new { api = sampler.Sample(), worker = w?.System });
                }
            )
            .RequireAuthorization(Scopes.MetricsRead);
    }
}

public sealed class RateLimitSettings
{
    public int PermitPerMinute { get; set; } = 30;
    public int BearerIpPermitPerMinute { get; set; } = 300;
    public int BearerMaxTrackedPartitions { get; set; } = 10_000;

    public IReadOnlyList<string> BearerValidationErrors()
    {
        var errors = new List<string>();
        if (PermitPerMinute is < 1 or > 1_000_000)
            errors.Add("RateLimit:PermitPerMinute must be in 1..1000000 for Bearer.");
        if (
            BearerIpPermitPerMinute is < 1 or > 1_000_000
            || BearerIpPermitPerMinute < PermitPerMinute
        )
            errors.Add(
                "RateLimit:BearerIpPermitPerMinute must be in 1..1000000 and at least PermitPerMinute."
            );
        if (BearerMaxTrackedPartitions is < 2 or > 100_000)
            errors.Add("RateLimit:BearerMaxTrackedPartitions must be in 2..100000.");
        return errors;
    }
}

public sealed class RateLimitSettingsValidator(BearerRequestClassifier classifier)
    : IValidateOptions<RateLimitSettings>
{
    public ValidateOptionsResult Validate(string? name, RateLimitSettings options)
    {
        if (!classifier.IsRegistered)
            return ValidateOptionsResult.Success;
        var errors = options.BearerValidationErrors();
        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }
}
