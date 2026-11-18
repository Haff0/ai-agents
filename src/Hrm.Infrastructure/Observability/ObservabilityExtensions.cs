using Hrm.Application.Abstractions.Security;
using Hrm.Application.Observability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Events;

namespace Hrm.Infrastructure.Observability;

public static class ObservabilityExtensions
{
    public static IServiceCollection AddHrmObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName
    )
    {
        services.AddSerilog(
            (sp, logger) =>
            {
                // Snapshot tại startup, không trông cậy Microsoft AddFilter lọc SerilogLoggerFactory.
                var oidcEnabled = configuration.GetValue<bool>("Auth:Oidc:Enabled");
                logger
                    .MinimumLevel.Information()
                    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                    .Enrich.FromLogContext()
                    .Enrich.WithProperty("Service", serviceName)
                    .Filter.ByExcluding(entry => oidcEnabled && IsJwtBearerLog(entry))
                    .WriteTo.Console(new RedactingJsonFormatter(sp.GetService<IOutputRedactor>()));
            },
            preserveStaticLogger: true
        );

        var telemetry = services
            .AddOpenTelemetry()
            .ConfigureResource(r =>
                r.AddService(serviceName, serviceVersion: HrmTelemetry.Version)
            );
        telemetry.WithMetrics(metrics =>
        {
            metrics.AddMeter(
                HrmTelemetry.MeterName,
                "Hrm.Indexing",
                "Hrm.Chat",
                Hrm.Application.Abstractions.Plans.PlanRunMetrics.MeterName
            );
            if (configuration.GetValue<bool>("Observability:OtlpEnabled"))
                metrics.AddOtlpExporter();
        });
        telemetry.WithTracing(traces =>
        {
            traces.AddSource(HrmTelemetry.ActivitySourceName);
            if (configuration.GetValue<bool>("Observability:OtlpEnabled"))
                traces.AddOtlpExporter();
        });
        return services;
    }

    /// <summary>Loại validation detail theo SourceContext trước sink, không dựa vào hình dạng token để redact.</summary>
    public static bool IsJwtBearerLog(LogEvent entry) =>
        entry.Properties.TryGetValue("SourceContext", out var source)
        && source is ScalarValue { Value: string category }
        && category.StartsWith(
            "Microsoft.AspNetCore.Authentication.JwtBearer",
            StringComparison.Ordinal
        );
}
