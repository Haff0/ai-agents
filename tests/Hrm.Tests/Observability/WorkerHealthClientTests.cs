using System.Net;
using System.Text;
using System.Text.Json;
using Hrm.Api.Health;
using Microsoft.Extensions.Configuration;

namespace Hrm.Tests.Observability;

/// <summary>Plan 049, Phase 2: <see cref="WorkerHealthClient"/> đọc trường <c>system</c>, cache theo TTL/<c>maxAge</c> và không ném khi Worker lỗi.</summary>
public sealed class WorkerHealthClientTests
{
    private const string WithSystem = """
        {"consuming":true,"blocked":false,"probed":true,"cli":[{"name":"claude","available":true}],
         "system":{"cpuCount":8,"memTotalBytes":1024}}
        """;
    private const string Legacy = """{"consuming":true,"blocked":false,"probed":false,"cli":[]}""";

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(20, ct);
            return respond();
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (WorkerHealthClient Client, StubHandler Handler) Make(
        Func<HttpResponseMessage> respond
    )
    {
        var handler = new StubHandler(respond);
        var config = new ConfigurationBuilder().Build();
        return (new WorkerHealthClient(new StubFactory(handler), config), handler);
    }

    [Fact]
    public async Task Get_ParsesSystemSection()
    {
        var (client, _) = Make(() => Json(WithSystem));

        var snap = await client.GetAsync(CancellationToken.None);

        Assert.NotNull(snap);
        Assert.True(snap!.Consuming);
        Assert.True(snap.Cli["claude"]);
        Assert.NotNull(snap.System);
        Assert.Equal(8, snap.System!.Value.GetProperty("cpuCount").GetInt32());
    }

    [Fact]
    public async Task Get_WorkerWithoutSystemSection_StillParses_AndSystemIsNull()
    {
        var (client, _) = Make(() => Json(Legacy));

        var snap = await client.GetAsync(CancellationToken.None);

        Assert.NotNull(snap);
        Assert.Null(snap!.System);
    }

    [Fact]
    public async Task Get_SystemElementSurvivesDisposalOfTheResponseDocument()
    {
        var (client, _) = Make(() => Json(WithSystem));

        var snap = await client.GetAsync(CancellationToken.None);

        // Nếu thiếu Clone() thì JsonElement trỏ vào JsonDocument đã dispose và ném ObjectDisposedException.
        Assert.Equal(1024, snap!.System!.Value.GetProperty("memTotalBytes").GetInt64());
        _ = JsonSerializer.Serialize(snap.System.Value);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{"consuming":true}""")]
    public async Task Get_BadResponse_ReturnsNull(HttpStatusCode code, string body)
    {
        var (client, _) = Make(() => Json(body, code));

        Assert.Null(await client.GetAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Get_HandlerThrows_ReturnsNull()
    {
        var (client, _) = Make(() => throw new HttpRequestException("down"));

        Assert.Null(await client.GetAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Get_WithinTtl_UsesCache()
    {
        var (client, handler) = Make(() => Json(WithSystem));

        await client.GetAsync(CancellationToken.None);
        await client.GetAsync(CancellationToken.None);

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Get_ShorterMaxAge_ForcesReload()
    {
        var (client, handler) = Make(() => Json(WithSystem));

        await client.GetAsync(CancellationToken.None);
        await Task.Delay(60);
        await client.GetAsync(CancellationToken.None, TimeSpan.FromMilliseconds(10));

        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Get_ConcurrentCallers_FetchOnlyOnce()
    {
        var (client, handler) = Make(() => Json(WithSystem));

        var results = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => client.GetAsync(CancellationToken.None))
        );

        Assert.Equal(1, handler.Calls);
        Assert.All(results, r => Assert.NotNull(r));
    }

    [Fact]
    public async Task Get_CallerCancellation_Propagates()
    {
        var (client, _) = Make(() => Json(WithSystem));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync(cts.Token));
    }
}
