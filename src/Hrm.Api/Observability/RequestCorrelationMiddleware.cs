using System.Diagnostics;
using System.Text.RegularExpressions;
using Hrm.Application.Observability;
using Microsoft.AspNetCore.Routing;

namespace Hrm.Api.Observability;

public sealed class RequestCorrelationMiddleware
{
    private static readonly Regex SafeId = new("^[a-zA-Z0-9._-]{1,100}$", RegexOptions.Compiled);
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestCorrelationMiddleware> _logger;

    public RequestCorrelationMiddleware(
        RequestDelegate next,
        ILogger<RequestCorrelationMiddleware> logger
    )
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext http)
    {
        var supplied = http.Request.Headers[HrmTelemetry.CorrelationHeader].ToString();
        http.TraceIdentifier = SafeId.IsMatch(supplied) ? supplied : Guid.NewGuid().ToString("N");
        http.Response.Headers[HrmTelemetry.CorrelationHeader] = http.TraceIdentifier;
        http.Response.OnStarting(() =>
        {
            http.Response.Headers[HrmTelemetry.CorrelationHeader] = http.TraceIdentifier;
            return Task.CompletedTask;
        });
        using var scope = _logger.BeginScope(
            new Dictionary<string, object?>
            {
                ["CorrelationId"] = http.TraceIdentifier,
                ["TraceId"] = Activity.Current?.TraceId.ToString(),
            }
        );
        var clock = Stopwatch.StartNew();
        try
        {
            await _next(http);
        }
        finally
        {
            // Route templates contain no query parameters, request body, keys or unbounded user paths.
            var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
            _logger.LogInformation(
                "HTTP {Method} {Route} status={StatusCode} durationMs={DurationMs}",
                http.Request.Method,
                route,
                http.Response.StatusCode,
                clock.Elapsed.TotalMilliseconds
            );
        }
    }
}
