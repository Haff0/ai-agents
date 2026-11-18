using System.Diagnostics;
using System.Diagnostics.Metrics;
using Hrm.Application.Abstractions.Chat;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

public sealed class ConfiguredSupporterResponder(
    IOptions<RocketChatOptions> settings,
    IOptions<AiConnectionsOptions> connections,
    HttpSupporterResponder http,
    CliSupporterResponder cli,
    ILogger<ConfiguredSupporterResponder> logger
) : ISupporterResponder
{
    private static readonly Meter Meter = new("Hrm.Chat");
    private static readonly Counter<long> Generations = Meter.CreateCounter<long>(
        "hrm.chat.generations"
    );
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
        "hrm.chat.generation.duration",
        "s"
    );

    public async Task<SupporterAnswer> RespondAsync(SupporterInput input, CancellationToken ct)
    {
        if (
            !connections.Value.Connections.TryGetValue(
                settings.Value.AiConnection,
                out var connection
            )
        )
            throw new InvalidOperationException("chat.ai_connection_required");
        var backend = connection.Kind switch
        {
            AiConnectionKind.Http => "http",
            AiConnectionKind.Cli => "cli",
            _ => throw new InvalidOperationException("chat.ai_backend_invalid"),
        };
        var started = Stopwatch.GetTimestamp();
        var outcome = "failed";
        try
        {
            var answer = await (backend == "http" ? (ISupporterResponder)http : cli).RespondAsync(
                input,
                ct
            );
            outcome = "succeeded";
            return answer;
        }
        finally
        {
            Generations.Add(1, new("backend", backend), new("outcome", outcome));
            Duration.Record(
                Stopwatch.GetElapsedTime(started).TotalSeconds,
                new KeyValuePair<string, object?>("backend", backend)
            );
            logger.LogInformation("Haff generation backend {Backend}: {Outcome}", backend, outcome);
        }
    }
}
