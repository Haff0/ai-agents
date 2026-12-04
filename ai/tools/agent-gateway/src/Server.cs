using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ConnectAI.Abstractions;

namespace AgentGateway;

/// <summary>
/// Long-running mode: the same commands over HTTP on the loopback address only, with a bearer token.
/// One process keeps one thread-safe state, so limits and circuits hold across callers.
/// </summary>
public static class Server
{
    public const int DefaultPort = 8765;
    private const int MaxBodyBytes = 1_000_000;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static string TokenPath => StateStore.DefaultPath("token.txt");

    public static async Task<int> RunAsync(
        GatewayHost host,
        int port,
        Sensitivity defaultSensitivity,
        CancellationToken ct
    )
    {
        var token = LoadOrCreateToken();
        var state = StateStore.Load(host.StatePath);
        var saveGate = new object();

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            return Output.Error(
                Commands.ExitBadConfig,
                $"Cannot listen on 127.0.0.1:{port}: {ex.Message}"
            );
        }
        ct.Register(listener.Stop);
        Console.Error.WriteLine(
            $"agent-gateway listening on http://127.0.0.1:{port}/ (token file: {TokenPath})"
        );

        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception) when (ct.IsCancellationRequested || !listener.IsListening)
            {
                break;
            }
            _ = Task.Run(
                () => HandleAsync(context, host, token, state, saveGate, defaultSensitivity, ct),
                ct
            );
        }
        lock (saveGate)
            StateStore.Save(host.StatePath, state);
        return Commands.ExitOk;
    }

    private static async Task HandleAsync(
        HttpListenerContext context,
        GatewayHost host,
        string token,
        GatewayState state,
        object saveGate,
        Sensitivity defaultSensitivity,
        CancellationToken ct
    )
    {
        try
        {
            var request = context.Request;
            var path = request.Url!.AbsolutePath.TrimEnd('/');
            // Static UI shell contains no run data; all /api/runs* data endpoints still require the bearer token.
            if (request.HttpMethod == "GET" && path == "/runs")
            {
                await ReplyHtml(context, RunsStore.LoadDashboardHtml());
                return;
            }
            if (!Authorized(request, token))
            {
                await Reply(
                    context,
                    401,
                    new { ok = false, error = "Missing or wrong bearer token." }
                );
                return;
            }

            var post = request.HttpMethod == "POST";
            var caller = CallGuard.Read(
                request.Headers[CallGuard.CallerHeader],
                request.Headers[CallGuard.DepthHeader]
            );
            if (post && (path is "/run" or "/fanout") && CallGuard.Refusal(caller) is not null)
            {
                UsageLog.AppendRefusal(host.UsagePath, caller, path, "depth-exceeded", DateTime.UtcNow);
                await Reply(
                    context,
                    403,
                    new { ok = false, error = "depth-exceeded", detail = CallGuard.Refusal(caller) }
                );
                return;
            }
            if (request.HttpMethod == "GET" && path == "/health")
                await Reply(context, 200, new { ok = true });
            else if (request.HttpMethod == "GET" && path == "/status")
                await Reply(context, 200, StatusOf(host, state));
            else if (request.HttpMethod == "GET" && path.StartsWith("/api/runs", StringComparison.Ordinal))
                await HandleRunsApi(context, path);
            else if (post && path == "/run")
                await HandleRun(context, host, state, saveGate, defaultSensitivity, caller.Name, ct);
            else if (post && path == "/fanout")
                await HandleFanout(context, host, state, saveGate, defaultSensitivity, caller.Name, ct);
            else
                await Reply(
                    context,
                    404,
                    new
                    {
                        ok = false,
                        error = "Use GET /health, GET /status, GET /runs, GET /api/runs, POST /run or POST /fanout.",
                    }
                );
        }
        catch (Exception ex)
            when (ex is GatewayConfigException or JsonException or ArgumentException)
        {
            await Reply(context, 400, new { ok = false, error = ex.Message });
        }
        catch (Exception ex)
        {
            await Reply(
                context,
                500,
                new { ok = false, error = $"{ex.GetType().Name}: {ex.Message}" }
            );
        }
    }

    private sealed class RunBody
    {
        public string Combo { get; set; } = string.Empty;
        public string? Prompt { get; set; }
        public string? System { get; set; }
        public string? Model { get; set; }
        public int? MaxTokens { get; set; }
        public string? Sensitivity { get; set; }
    }

    private static async Task HandleRun(
        HttpListenerContext context,
        GatewayHost host,
        GatewayState state,
        object saveGate,
        Sensitivity defaultSensitivity,
        string caller,
        CancellationToken ct
    )
    {
        var body =
            JsonSerializer.Deserialize<RunBody>(await ReadBody(context), ReadOptions)
            ?? throw new GatewayConfigException("Empty body.");
        if (string.IsNullOrEmpty(body.Prompt))
            throw new GatewayConfigException("Missing prompt.");
        var declared = Enum.TryParse<Sensitivity>(body.Sensitivity, true, out var value)
            ? value
            : defaultSensitivity;
        var result = await Commands.RunCoreAsync(
            host,
            body.Combo,
            new AiTextRequest(body.Prompt, body.System, body.Model, body.MaxTokens),
            declared,
            state,
            ct,
            caller
        );
        lock (saveGate)
            StateStore.Save(host.StatePath, state);
        await Reply(
            context,
            result.Ok ? 200
                : result.PolicyBlocked ? 403
                : 502,
            result
        );
    }

    private static async Task HandleFanout(
        HttpListenerContext context,
        GatewayHost host,
        GatewayState state,
        object saveGate,
        Sensitivity defaultSensitivity,
        string caller,
        CancellationToken ct
    )
    {
        var file = Fanout.Parse(await ReadBody(context));
        // An HTTP caller must not make the server read local files.
        if (file.Jobs.Any(j => j.PromptFile is not null))
            throw new GatewayConfigException(
                "promptFile is not allowed over HTTP; send prompt instead."
            );
        var report = await Fanout.ExecuteAsync(
            host,
            file,
            Environment.CurrentDirectory,
            null,
            defaultSensitivity,
            state,
            ct,
            caller
        );
        lock (saveGate)
            StateStore.Save(host.StatePath, state);
        await Reply(context, 200, report);
    }

    private static object StatusOf(GatewayHost host, GatewayState state)
    {
        var now = DateTime.UtcNow;
        lock (state)
            return new
            {
                ok = true,
                openCircuits = state
                    .Circuits.Where(c => c.Value.OpenUntilUtc > now)
                    .Select(c => new
                    {
                        connection = c.Key,
                        reason = c.Value.Reason,
                        openUntilUtc = c.Value.OpenUntilUtc,
                    })
                    .ToList(),
                callsTodayUtc = host
                    .Connections.Keys.Select(name => new
                    {
                        connection = name,
                        calls = state.CallsToday(name, now),
                    })
                    .Where(t => t.calls > 0)
                    .ToList(),
            };
    }

    private static bool Authorized(HttpListenerRequest request, string token)
    {
        var header = request.Headers["Authorization"];
        if (header is null || !header.StartsWith("Bearer ", StringComparison.Ordinal))
            return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(header[7..].Trim()),
            Encoding.UTF8.GetBytes(token)
        );
    }

    private static async Task<string> ReadBody(HttpListenerContext context)
    {
        if (context.Request.ContentLength64 > MaxBodyBytes)
            throw new GatewayConfigException("Body is too large.");
        using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        return text.Length > MaxBodyBytes
            ? throw new GatewayConfigException("Body is too large.")
            : text;
    }

    private static async Task HandleRunsApi(HttpListenerContext context, string path)
    {
        if (path == "/api/runs")
        {
            await Reply(context, 200, RunsStore.ListRuns());
            return;
        }
        var parts = path["/api/runs/".Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            await Reply(context, 404, new { ok = false, error = "Run not found." });
            return;
        }
        var runId = Uri.UnescapeDataString(parts[0]);
        object? payload = parts.Length switch
        {
            1 => RunsStore.GetRun(runId),
            2 when parts[1] == "events" => RunsStore.ReadJsonlTail(runId, "events.jsonl"),
            2 when parts[1] == "activity" => RunsStore.ReadJsonlTail(runId, "activity.jsonl"),
            2 when parts[1] == "plan" => RunsStore.ReadPlan(runId),
            3 when parts[1] == "live" => RunsStore.ReadLiveLog(runId, Uri.UnescapeDataString(parts[2])),
            _ => null,
        };
        if (payload is null)
            await Reply(context, 404, new { ok = false, error = "Run or resource not found." });
        else
            await Reply(context, 200, payload);
    }

    private static async Task ReplyHtml(HttpListenerContext context, string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            await Reply(context, 500, new { ok = false, error = "Dashboard resource missing." });
            return;
        }
        var bytes = Encoding.UTF8.GetBytes(html);
        context.Response.StatusCode = 200;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private static async Task Reply(HttpListenerContext context, int status, object body)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, Output.Options));
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    /// <summary>The token is random, kept in a per-user file, and never printed.</summary>
    private static string LoadOrCreateToken()
    {
        var fromEnv = Environment.GetEnvironmentVariable("AGENT_GATEWAY_TOKEN");
        if (!string.IsNullOrWhiteSpace(fromEnv))
            return fromEnv.Trim();
        if (
            File.Exists(TokenPath) && File.ReadAllText(TokenPath).Trim() is { Length: > 0 } existing
        )
            return existing;
        Directory.CreateDirectory(Path.GetDirectoryName(TokenPath)!);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        File.WriteAllText(TokenPath, token);
        return token;
    }
}
