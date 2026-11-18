using System.Collections.Concurrent;
using System.Text.Json;
using ConnectAI.Cli;
using Hrm.Application.Abstractions.Laya;
using Hrm.Infrastructure.CodeSearch;
using Hrm.Infrastructure.Laya;
using Hrm.Infrastructure.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Hrm.Api.Health;

// Quy ước chung (plan 018): mỗi check chỉ trả mô tả NGẮN do mình viết, không đưa thông điệp ngoại lệ (có thể chứa host,
// chuỗi kết nối) ra ngoài vì endpoint cho phép ẩn danh. Thời hạn từng check do đăng ký (Health:CheckTimeoutSeconds) cưỡng chế;
// check phải tôn trọng CancellationToken để không treo.

public sealed class PostgresHealthCheck : IHealthCheck
{
    private readonly AppDbContext _db;

    public PostgresHealthCheck(AppDbContext db) => _db = db;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken ct = default
    )
    {
        try
        {
            return await _db.Database.CanConnectAsync(ct)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("postgres unreachable");
        }
        catch (OperationCanceledException)
        {
            throw; // hết hạn do HealthCheckService cưỡng chế: báo "timeout" thay vì "unreachable"
        }
        catch (Exception)
        {
            return HealthCheckResult.Unhealthy("postgres unreachable");
        }
    }
}

/// <summary>
/// Qdrant chỉ phục vụ tìm kiếm mã nên là phụ thuộc TUỲ CHỌN: chưa cấu hình endpoint thì bỏ qua; lỗi thì trả trạng thái theo
/// <see cref="HealthCheckRegistration.FailureStatus"/> (<c>Degraded</c> mặc định = vẫn ready/200; <c>Health:RequireQdrant=true</c> → Unhealthy/503).
/// </summary>
public sealed class QdrantHealthCheck : IHealthCheck
{
    private readonly IHttpClientFactory _http;
    private readonly IOptions<QdrantOptions> _options;

    public QdrantHealthCheck(IHttpClientFactory http, IOptions<QdrantOptions> options)
    {
        _http = http;
        _options = options;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken ct = default
    )
    {
        var endpoint = _options.Value.Endpoint;
        if (string.IsNullOrWhiteSpace(endpoint))
            return HealthCheckResult.Healthy("not configured");

        var failure = context.Registration?.FailureStatus ?? HealthStatus.Unhealthy;
        var client = _http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(3);
        // Probe lives in ConnectAI (plan 041); cancellation by the caller still propagates.
        return await QdrantClient.ProbeHealthAsync(client, _options.Value, ct)
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(failure, "qdrant unreachable");
    }
}

public sealed class RabbitMqHealthCheck : IHealthCheck
{
    private readonly IConfiguration _config;

    public RabbitMqHealthCheck(IConfiguration config) => _config = config;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken ct = default
    )
    {
        var host = _config["Rabbit:Host"];
        if (string.IsNullOrWhiteSpace(host))
            return HealthCheckResult.Healthy("not configured");
        var port = int.TryParse(_config["Rabbit:Port"], out var p) ? p : 5672;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(host, port, cts.Token);
            return HealthCheckResult.Healthy();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return HealthCheckResult.Unhealthy("rabbitmq unreachable");
        }
    }
}

/// <summary>Redis là phụ thuộc tuỳ chọn ở mức health: chưa cấu hình thì bỏ qua; lỗi kết nối TCP → Degraded.</summary>
public sealed class RedisHealthCheck : IHealthCheck
{
    private readonly IConfiguration _config;

    public RedisHealthCheck(IConfiguration config) => _config = config;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken ct = default
    )
    {
        var host = _config["Redis:Host"];
        if (string.IsNullOrWhiteSpace(host))
            return HealthCheckResult.Healthy("not configured");
        var port = int.TryParse(_config["Redis:Port"], out var p) ? p : 6379;
        var failure = context.Registration?.FailureStatus ?? HealthStatus.Unhealthy;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(host, port, cts.Token);
            return HealthCheckResult.Healthy();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new HealthCheckResult(failure, "redis unreachable");
        }
    }
}

/// <summary>Laya (shadow mode) là phụ thuộc tuỳ chọn: tắt thì bỏ qua; không phản hồi → trạng thái theo FailureStatus (Degraded).</summary>
public sealed class LayaHealthCheck : IHealthCheck
{
    private readonly ILayaClient _laya;
    private readonly IOptions<LayaOptions> _options;

    public LayaHealthCheck(ILayaClient laya, IOptions<LayaOptions> options)
    {
        _laya = laya;
        _options = options;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken ct = default
    )
    {
        if (!_options.Value.Enabled)
            return HealthCheckResult.Healthy("disabled");
        var failure = context.Registration?.FailureStatus ?? HealthStatus.Unhealthy;
        var cached = _cache;
        var healthy =
            cached is { } c && DateTime.UtcNow - c.At < CacheTtl ? c.Healthy : await ProbeAsync(ct);
        return healthy
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(failure, "laya unreachable");
    }

    // Endpoint ẩn danh, dashboard gọi liên tục: chờ ngắn và cache kết quả để Laya treo không làm /health/ready chậm.
    // Đăng ký singleton (xem HardeningExtensions) nên cache dùng chung giữa các lần gọi.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(800);
    private (bool Healthy, DateTime At)? _cache;

    private async Task<bool> ProbeAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ProbeTimeout);
        var healthy = await _laya.IsHealthyAsync(cts.Token);
        _cache = (healthy, DateTime.UtcNow);
        return healthy;
    }
}

/// <summary>
/// Một AI CLI (claude/codex/gemini/...) có chạy được trên host của API không: chạy <c>&lt;cli&gt; --version</c> qua
/// <see cref="CliPreflight.ProbeAsync"/> (cùng cách preflight của Worker). Endpoint ẩn danh và gọi liên tục nên kết quả được CACHE
/// <see cref="CacheTtl"/> và probe chạy NỀN: lần đầu chưa có kết quả trả Degraded "checking", không chặn quá thời hạn của check.
/// Chỉ trả mô tả ngắn (không đưa đường dẫn/phiên bản/lỗi gốc ra ngoài).
/// </summary>
public sealed class AiCliHealthCheck : IHealthCheck
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);

    private sealed record Entry(DateTimeOffset At, bool Available);

    private static readonly ConcurrentDictionary<string, Entry> Cache = new();
    private static readonly ConcurrentDictionary<string, Task> Running = new();

    private readonly string _cli;
    private readonly IOptionsMonitor<AiCliOptions> _options;

    public AiCliHealthCheck(string cli, IOptionsMonitor<AiCliOptions> options)
    {
        _cli = cli;
        _options = options;
    }

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken ct = default
    )
    {
        var failure = context.Registration?.FailureStatus ?? HealthStatus.Degraded;
        var now = DateTimeOffset.UtcNow;

        if (!Cache.TryGetValue(_cli, out var entry) || now - entry.At > CacheTtl)
            StartProbe();

        if (entry is null)
            return Task.FromResult(new HealthCheckResult(failure, "checking"));
        return Task.FromResult(
            entry.Available
                ? HealthCheckResult.Healthy("cli available")
                : new HealthCheckResult(failure, "cli not available")
        );
    }

    private void StartProbe()
    {
        Running.GetOrAdd(
            _cli,
            _ =>
                Task.Run(async () =>
                {
                    try
                    {
                        _options.CurrentValue.Providers.TryGetValue(_cli, out var provider);
                        var r = await CliPreflight.ProbeAsync(
                            _cli,
                            provider,
                            ProbeTimeout,
                            CancellationToken.None
                        );
                        Cache[_cli] = new Entry(DateTimeOffset.UtcNow, r.Available);
                    }
                    catch (Exception)
                    {
                        Cache[_cli] = new Entry(DateTimeOffset.UtcNow, false);
                    }
                    finally
                    {
                        Running.TryRemove(_cli, out Task? _);
                    }
                })
        );
    }
}

/// <summary>Trạng thái Worker đọc từ cổng <c>/health</c> của nó (xem Worker WorkerHealthServer); null = không gọi được.</summary>
public sealed record WorkerSnapshot(
    bool Consuming,
    bool Blocked,
    bool Probed,
    IReadOnlyDictionary<string, bool> Cli,
    JsonElement? System = null
);

/// <summary>
/// Gọi <c>Worker:HealthEndpoint</c> (mặc định <c>http://127.0.0.1:9465/health</c>), cache vài giây để nhiều check dùng chung một lần gọi.
/// Mọi lỗi (không chạy, timeout, JSON sai) → null, không ném.
/// </summary>
public sealed class WorkerHealthClient
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(5);

    private readonly IHttpClientFactory _http;
    private readonly IConfiguration _config;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTimeOffset At, WorkerSnapshot? Value)? _cached;

    public WorkerHealthClient(IHttpClientFactory http, IConfiguration config)
    {
        _http = http;
        _config = config;
    }

    public async Task<WorkerSnapshot?> GetAsync(CancellationToken ct, TimeSpan? maxAge = null)
    {
        var ttl = maxAge ?? CacheTtl;
        if (_cached is { } c && DateTimeOffset.UtcNow - c.At < ttl)
            return c.Value;
        await _gate.WaitAsync(ct);
        try
        {
            if (_cached is { } c2 && DateTimeOffset.UtcNow - c2.At < ttl)
                return c2.Value;
            var snapshot = await FetchAsync(ct);
            _cached = (DateTimeOffset.UtcNow, snapshot);
            return snapshot;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<WorkerSnapshot?> FetchAsync(CancellationToken ct)
    {
        var url = _config["Worker:HealthEndpoint"] ?? "http://127.0.0.1:9465/health";
        try
        {
            var client = _http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(2);
            using var res = await client.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode)
                return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var cli = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("cli", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var e in arr.EnumerateArray())
                    cli[e.GetProperty("name").GetString() ?? ""] = e.GetProperty("available")
                        .GetBoolean();
            return new WorkerSnapshot(
                root.GetProperty("consuming").GetBoolean(),
                root.GetProperty("blocked").GetBoolean(),
                root.GetProperty("probed").GetBoolean(),
                cli,
                root.TryGetProperty("system", out var sys) ? sys.Clone() : null
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>Tiến trình Worker: gọi được cổng health và đang nhận job. Tuỳ chọn ở mức API nên lỗi chỉ Degraded.</summary>
public sealed class WorkerHealthCheck : IHealthCheck
{
    private readonly WorkerHealthClient _client;

    public WorkerHealthCheck(WorkerHealthClient client) => _client = client;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken ct = default
    )
    {
        var failure = context.Registration?.FailureStatus ?? HealthStatus.Degraded;
        var w = await _client.GetAsync(ct);
        if (w is null)
            return new HealthCheckResult(failure, "worker unreachable");
        if (w.Blocked)
            return new HealthCheckResult(failure, "blocked by preflight");
        return w.Consuming
            ? HealthCheckResult.Healthy("consuming")
            : new HealthCheckResult(failure, "not consuming");
    }
}

/// <summary>Một AI CLI theo góc nhìn của WORKER (preflight chạy trên host/ảnh của Worker, khác với API).</summary>
public sealed class WorkerAiCliHealthCheck : IHealthCheck
{
    private readonly string _cli;
    private readonly WorkerHealthClient _client;

    public WorkerAiCliHealthCheck(string cli, WorkerHealthClient client)
    {
        _cli = cli;
        _client = client;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken ct = default
    )
    {
        var failure = context.Registration?.FailureStatus ?? HealthStatus.Degraded;
        var w = await _client.GetAsync(ct);
        if (w is null)
            return new HealthCheckResult(failure, "worker unreachable");
        if (!w.Probed)
            return new HealthCheckResult(failure, "not probed yet");
        return w.Cli.TryGetValue(_cli, out var ok) && ok
            ? HealthCheckResult.Healthy("cli available")
            : new HealthCheckResult(failure, "cli not available");
    }
}
