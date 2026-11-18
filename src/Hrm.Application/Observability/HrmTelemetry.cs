using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Hrm.Contracts.Common;

namespace Hrm.Application.Observability;

/// <summary>
/// Điểm phát metrics/trace của hệ thống (plan 007). Dùng <c>System.Diagnostics</c> thuần nên không phụ thuộc thư viện xuất:
/// Api/Worker đăng ký <see cref="MeterName"/> và <see cref="ActivitySourceName"/> với OpenTelemetry (Prometheus/OTLP).
/// Không instrument nào mang nội dung prompt hay mã nguồn: chỉ nhãn có tập giá trị nhỏ (status, model, tier, cli).
/// </summary>
public static class HrmTelemetry
{
    public const string MeterName = "Hrm";
    public const string ActivitySourceName = "Hrm";
    public const string Version = "1.0.0";

    /// <summary>Tên header/thuộc tính mang CorrelationId xuyên API → RabbitMQ → Worker.</summary>
    public const string CorrelationHeader = "X-Correlation-Id";

    public static readonly Meter Meter = new(MeterName, Version);
    public static readonly ActivitySource Activities = new(ActivitySourceName, Version);

    public static string SerializeEvent(IntegrationEvent integrationEvent) =>
        JsonSerializer.Serialize(
            integrationEvent with
            {
                TraceParent = integrationEvent.TraceParent ?? Activity.Current?.Id,
            },
            integrationEvent.GetType()
        );

    public static Activity? StartConsumer(string? traceParent)
    {
        ActivityContext.TryParse(traceParent, null, isRemote: true, out var parent);
        return Activities.StartActivity("hrm.worker.process", ActivityKind.Consumer, parent);
    }

    // Tên instrument KHÔNG kèm hậu tố: exporter Prometheus tự thêm `_total` cho counter và `_seconds` cho đơn vị "s",
    // cho ra đúng `hrm_runs_total`, `hrm_run_duration_seconds`, `hrm_cost_usd_total`.
    public static readonly Counter<long> Runs = Meter.CreateCounter<long>(
        "hrm_runs",
        unit: "{run}",
        description: "AI CLI runs finished, by status and model."
    );

    public static readonly Histogram<double> RunDuration = Meter.CreateHistogram<double>(
        "hrm_run_duration",
        unit: "s",
        description: "Wall-clock duration of an AI CLI run."
    );

    public static readonly Counter<double> CostUsd = Meter.CreateCounter<double>(
        "hrm_cost_usd",
        unit: "{usd}",
        description: "Estimated spend in USD, by model."
    );

    public static readonly Counter<long> Tokens = Meter.CreateCounter<long>(
        "hrm_tokens",
        unit: "{token}",
        description: "Tokens consumed, by direction (input/output) and model."
    );

    public static readonly Counter<long> BudgetBlocked = Meter.CreateCounter<long>(
        "hrm_budget_blocked",
        unit: "{run}",
        description: "Runs refused because a budget was exhausted, by scope."
    );

    public static void RecordRun(string status, string model, string tier, double durationSeconds)
    {
        Runs.Add(
            1,
            new KeyValuePair<string, object?>("status", status),
            new KeyValuePair<string, object?>("model", model)
        );
        RunDuration.Record(
            durationSeconds,
            new KeyValuePair<string, object?>("status", status),
            new KeyValuePair<string, object?>("model", model),
            new KeyValuePair<string, object?>("tier", tier)
        );
    }

    public static void RecordUsage(
        string model,
        long? inputTokens,
        long? outputTokens,
        decimal? costUsd
    )
    {
        var tag = new KeyValuePair<string, object?>("model", model);
        if (inputTokens is > 0)
            Tokens.Add(
                inputTokens.Value,
                tag,
                new KeyValuePair<string, object?>("direction", "input")
            );
        if (outputTokens is > 0)
            Tokens.Add(
                outputTokens.Value,
                tag,
                new KeyValuePair<string, object?>("direction", "output")
            );
        if (costUsd is > 0)
            CostUsd.Add((double)costUsd.Value, tag);
    }

    public static void RecordBudgetBlocked(string scope) =>
        BudgetBlocked.Add(1, new KeyValuePair<string, object?>("scope", scope));
}
