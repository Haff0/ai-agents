using System.Net;
using System.Text.Json;
using Hrm.Tests.Tenancy;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Observability;

/// <summary>Plan 049, Phase 1: <c>/health/system</c> cần scope <c>metrics:read</c> như <c>/metrics</c>.</summary>
public sealed class SystemHealthApiTests : IClassFixture<SystemHealthApiTests.Factory>
{
    public sealed class Factory : TenancyApiFactory
    {
        protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig() =>
            new Dictionary<string, string?> { ["Auth:ApiKeys:0:Scopes:6"] = "metrics:read" };
    }

    private readonly Factory _factory;
    private readonly TenancyClient _client;

    public SystemHealthApiTests(Factory factory)
    {
        _factory = factory;
        _client = new TenancyClient(factory);
    }

    [Fact]
    public async Task SystemHealth_WithoutKey_IsUnauthorized()
    {
        var res = await _factory.CreateClient().GetAsync("/health/system");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task SystemHealth_KeyWithoutMetricsScope_IsForbidden()
    {
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _client.GetAsync(Bob, "/health/system")).Status
        );
    }

    [Fact]
    public async Task SystemHealth_WithMetricsScope_ReturnsApiSample_AndNullWorkerWhenUnreachable()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/system");
        request.Headers.Add("X-Api-Key", KeyOf(Alice));
        var res = await _factory.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var api = doc.RootElement.GetProperty("api");
        Assert.True(api.GetProperty("cpuCount").GetInt32() > 0);
        Assert.True(api.GetProperty("memTotalBytes").GetInt64() > 0);
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("worker").ValueKind);
    }
}
