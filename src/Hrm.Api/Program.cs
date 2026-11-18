using Hrm.Api.Audit;
using Hrm.Api.Auth;
using Hrm.Api.Contract;
using Hrm.Api.Observability;
using Hrm.Application;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Observability;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace AI_Tool_Management
{
    public class Program
    {
        public static void Main(string[] args)
        {
            Hrm.Api.Configuration.DotEnvLoader.LoadIfDevelopment(); // dev: nạp .env.local/.env cho `dotnet run` trần
            var exportPath = args.Length == 2 && args[0] == "--export-openapi" ? args[1] : null;
            var builder = WebApplication.CreateBuilder(exportPath is null ? args : []);
            ConfigureServices(builder);

            var app = builder.Build();
            if (exportPath is not null)
            {
                app.MapControllers();
                OpenApiExport.Write(app.Services, exportPath);
                return;
            }
            ConfigurePipeline(app);
            app.Run();
        }

        private static void ConfigureServices(WebApplicationBuilder builder)
        {
            builder.Services.AddHrmObservability(builder.Configuration, "Hrm.Api");
            builder
                .Services.AddOpenTelemetry()
                .WithMetrics(m => m.AddPrometheusExporter())
                .WithTracing(t =>
                    t.AddAspNetCoreInstrumentation(o =>
                    {
                        o.RecordException = false;
                        o.EnrichWithHttpRequest = (activity, _) =>
                        {
                            AuthenticationTelemetry.SanitizeActivity(activity);
                        };
                    })
                );

            // Add services to the container.
            builder.Services.AddInfrastructure(builder.Configuration);
            builder.Services.AddApplication();

            builder
                .Services.AddControllers()
                .AddJsonOptions(o =>
                    o.JsonSerializerOptions.Converters.Add(
                        new System.Text.Json.Serialization.JsonStringEnumConverter()
                    )
                );
            // Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddApiKeySwagger();
            builder.Services.AddApiKeyAuth(builder.Configuration);
            builder.Services.AddOidcAuth(builder.Configuration);
            builder.Services.AddApiHardening(builder.Configuration);
            builder.Services.AddDashboardCors(); // plan 009: dashboard ở origin khác (Cors:AllowedOrigins, mặc định tắt)
            builder.Services.AddScoped<Hrm.Api.Tenancy.ProjectScopeResolver>();
            builder.Services.AddApiContract(builder.Configuration);
            builder.Services.AddAuditApi(); // nhật ký kiểm toán (plan 025): ghi 401/403 và mã tương quan
        }

        private static void ConfigurePipeline(WebApplication app)
        {
            app.UseMiddleware<RequestCorrelationMiddleware>();
            app.UseApiContractErrors();
            app.UseMiddleware<LegacyRouteHeadersMiddleware>();

            // Dev: Database:AutoMigrate=true áp migration khi khởi động (mặc định tắt, Production bị từ chối).
            // Môi trường thật dùng service `hrm-migrate` (plan 016).
            app.Services.ApplyAutoMigrationsIfEnabledAsync(app.Environment.EnvironmentName)
                .GetAwaiter()
                .GetResult();

            // Tenancy:RowLevelSecurity:ApplyOnStartup=true áp/gỡ policy RLS Postgres (mặc định tắt; plan 015 phase 6).
            app.Services.ApplyOnStartupIfConfiguredAsync().GetAwaiter().GetResult();

            // Configure the HTTP request pipeline.
            if (app.Environment.IsDevelopment())
            {
                app.UseSwagger();
                app.UseSwaggerUI();
            }

            app.UseHttpsRedirection();
            app.UseStaticFiles(); // dashboard health tĩnh ở /ui/health.html

            // Trước rate limit/xác thực: preflight OPTIONS không mang X-Api-Key và được trả lời ngay.
            app.UseCors(DashboardCors.PolicyName);
            app.UseMiddleware<BearerRateLimitMiddleware>();
            app.UseRateLimiter();
            app.UseAuthentication();
            app.UseMiddleware<AuthenticationTelemetry>();
            app.UseMiddleware<Hrm.Api.Tenancy.TenantContextMiddleware>();
            app.UseAuditCorrelation();
            app.UseAuthorization();

            app.MapControllers();
            app.MapApiHealth();
            app.MapPrometheusScrapingEndpoint("/metrics").RequireAuthorization(Scopes.MetricsRead);
        }
    }
}
