using Hrm.Cli;
using Hrm.Cli.Client;

namespace Hrm.Tests.Cli;

public sealed record CliResult(int Code, string Out, string Err)
{
    public string All => Out + Err;
}

/// <summary>Chạy <see cref="AitaskApp"/> trong tiến trình test với stdout/stderr/stdin/môi trường giả.</summary>
public sealed class CliHarness
{
    public const string ApiKey = "test-key-super-secret-123";

    public CliHarness(Uri? baseUri, HttpClient? http = null)
    {
        Http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        if (baseUri is not null)
            Env["AITASK_URL"] = baseUri.ToString();
        Env["AITASK_API_KEY"] = ApiKey;
    }

    public HttpClient Http { get; }
    public Dictionary<string, string?> Env { get; } = new();
    public string? Stdin { get; set; }
    public string? Secret { get; set; }
    public string? ConfigPath { get; set; }

    /// <summary>Các khoảng chờ mà app yêu cầu (đã bỏ qua thật để test chạy nhanh).</summary>
    public List<TimeSpan> Delays { get; } = new();

    public WatchOptions Watch { get; set; } =
        new() { InitialBackoff = TimeSpan.FromSeconds(1), MaxBackoff = TimeSpan.FromSeconds(8) };
    public TimeSpan SseIdleTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public async Task<CliResult> RunAsync(params string[] args) =>
        await RunAsync(CancellationToken.None, args);

    public async Task<CliResult> RunAsync(CancellationToken ct, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var app = new AitaskApp(
            Http,
            stdout,
            stderr,
            () => Stdin,
            name => Env.GetValueOrDefault(name),
            new AitaskOptions
            {
                ConfigPath = ConfigPath,
                ReadSecret = _ => Secret,
                Delay = (t, token) =>
                {
                    lock (Delays)
                        Delays.Add(t);
                    return Task.CompletedTask;
                },
                Watch = Watch,
                SseIdleTimeout = SseIdleTimeout,
            }
        );
        var code = await app.RunAsync(args, ct);
        return new CliResult(code, stdout.ToString(), stderr.ToString());
    }
}
