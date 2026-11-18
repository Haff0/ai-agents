using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Tests.Cli;

public sealed record RecordedRequest(
    string Method,
    string PathAndQuery,
    IReadOnlyDictionary<string, string> Headers,
    string Body
)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
}

/// <summary>
/// Server HTTP thật (Kestrel, cổng ngẫu nhiên, chỉ loopback) giả lập API để thử client với mạng thật:
/// mã trạng thái tuỳ ý, SSE, ngắt kết nối giữa chừng. Mỗi yêu cầu được ghi lại để kiểm tra header/body.
/// </summary>
public sealed class FakeApiServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly WebApplication _app;
    private readonly List<RecordedRequest> _requests = new();

    private FakeApiServer(WebApplication app, Uri baseUri)
    {
        _app = app;
        BaseUri = baseUri;
    }

    public Uri BaseUri { get; }

    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (_requests)
                return _requests.ToList();
        }
    }

    /// <param name="handler">Nhận ngữ cảnh HTTP và chỉ số (từ 0) của yêu cầu thứ mấy tới server.</param>
    public static async Task<FakeApiServer> StartAsync(
        Func<HttpContext, int, Task> handler,
        string pathBase = ""
    )
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();

        FakeApiServer? self = null;
        var count = -1;
        app.Run(async ctx =>
        {
            string body;
            using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8))
                body = await reader.ReadToEndAsync();
            var headers = ctx.Request.Headers.ToDictionary(
                h => h.Key,
                h => h.Value.ToString(),
                StringComparer.OrdinalIgnoreCase
            );
            int index;
            lock (self!._requests)
            {
                index = ++count;
                self._requests.Add(
                    new RecordedRequest(
                        ctx.Request.Method,
                        ctx.Request.Path + ctx.Request.QueryString,
                        headers,
                        body
                    )
                );
            }
            await handler(ctx, index);
        });

        await app.StartAsync();
        var address = app
            .Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
            .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!
            .Addresses.First();
        self = new FakeApiServer(app, new Uri(address.TrimEnd('/') + pathBase + "/"));
        return self;
    }

    /// <summary>Cổng đã đóng: dùng để thử lỗi kết nối bị từ chối.</summary>
    public static Uri ClosedAddress()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return new Uri($"http://127.0.0.1:{port}/");
    }

    public static async Task Json(HttpContext ctx, int status, object body)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(body, Web));
    }

    public static async Task Problem(
        HttpContext ctx,
        int status,
        string title,
        string? detail = null
    )
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/problem+json";
        await ctx.Response.WriteAsync(
            JsonSerializer.Serialize(
                new
                {
                    type = "about:blank",
                    title,
                    status,
                    detail,
                },
                Web
            )
        );
    }

    /// <summary>Bắt đầu phản hồi SSE; gọi <see cref="SseEvent"/> để phát từng sự kiện.</summary>
    public static async Task BeginSse(HttpContext ctx)
    {
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "text/event-stream";
        ctx.Response.Headers.CacheControl = "no-cache";
        await ctx.Response.Body.FlushAsync();
    }

    public static async Task SseEvent(HttpContext ctx, object data, string name = "status")
    {
        await ctx.Response.WriteAsync(
            $"event: {name}\ndata: {JsonSerializer.Serialize(data, Web)}\n\n"
        );
        await ctx.Response.Body.FlushAsync();
    }

    /// <summary>
    /// Ngắt kết nối đột ngột (RST). Chờ một chút trước để client kịp đọc các sự kiện đã flush,
    /// vì RST có thể làm hệ điều hành bỏ dữ liệu chưa đọc.
    /// </summary>
    public static async Task AbortAsync(HttpContext ctx)
    {
        await Task.Delay(150);
        ctx.Abort();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
