using System.Net;
using System.Text.Json;
using ConnectAI.Cli;
using Hrm.Infrastructure.Observability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker;

/// <summary>
/// Cổng HTTP nhỏ cho API đọc trạng thái Worker (dashboard health): <c>GET /health</c> trả JSON gồm đang nhận job hay không,
/// bị chặn bởi preflight hay không và kết quả preflight từng AI CLI TRÊN HOST CỦA WORKER. Chỉ trả cờ true/false
/// (không đưa phiên bản, đường dẫn hay thông điệp lỗi gốc). Địa chỉ nghe lấy từ <c>Worker:HealthUrl</c>
/// (mặc định <c>http://127.0.0.1:9465/</c>; Docker đặt <c>http://+:9465/</c>; để trống = tắt). Lỗi mở cổng chỉ ghi cảnh báo.
/// </summary>
public sealed class WorkerHealthServer : BackgroundService
{
    public const string DefaultUrl = "http://127.0.0.1:9465/";

    private readonly WorkerStatus _status;
    private readonly CliAvailabilityRegistry _cli;
    private readonly SystemMetricsSampler _sampler;
    private readonly IConfiguration _config;
    private readonly ILogger<WorkerHealthServer> _logger;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    public WorkerHealthServer(
        WorkerStatus status,
        CliAvailabilityRegistry cli,
        SystemMetricsSampler sampler,
        IConfiguration config,
        ILogger<WorkerHealthServer> logger
    )
    {
        _status = status;
        _cli = cli;
        _sampler = sampler;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var url = _config["Worker:HealthUrl"] ?? DefaultUrl;
        if (string.IsNullOrWhiteSpace(url))
            return;
        if (!url.EndsWith('/'))
            url += "/";

        using var listener = new HttpListener();
        try
        {
            listener.Prefixes.Add(url);
            listener.Start();
        }
        catch (Exception ex) when (ex is HttpListenerException or ArgumentException)
        {
            _logger.LogWarning(ex, "Worker health endpoint không mở được tại {Url}", url);
            return;
        }

        _logger.LogInformation("Worker health endpoint lắng nghe tại {Url}health", url);
        using var _ = stoppingToken.Register(listener.Stop);
        while (!stoppingToken.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return; // listener đã dừng
            }

            try
            {
                Respond(ctx);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Worker health: lỗi khi trả lời");
            }
        }
    }

    private void Respond(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath.TrimEnd('/');
        if (ctx.Request.HttpMethod != "GET" || path != "/health")
        {
            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
            return;
        }

        var body = new
        {
            consuming = _status.IsConsuming,
            blocked = _status.BlockedReason is not null,
            startedAt = _startedAt,
            probed = _cli.HasProbed,
            system = _sampler.Sample(),
            cli = _cli.Results.Select(r => new { name = r.Cli, available = r.Available }),
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            body,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        );
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }
}
