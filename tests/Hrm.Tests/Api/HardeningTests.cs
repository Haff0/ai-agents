using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Hrm.Tests.Api;

public sealed class HardeningTests : IClassFixture<HardeningTests.Factory>
{
    private const string Key = "k";

    public sealed class Factory : WebApplicationFactory<AI_Tool_Management.Program>
    {
        protected override void ConfigureWebHost(
            Microsoft.AspNetCore.Hosting.IWebHostBuilder builder
        )
        {
            builder.ConfigureAppConfiguration(
                (_, cfg) =>
                    cfg.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Auth:ApiKeys:0:Name"] = "t",
                            ["Auth:ApiKeys:0:KeyHash"] = Convert
                                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key)))
                                .ToLowerInvariant(),
                            ["Auth:ApiKeys:0:Scopes:0"] = "work:read",
                            ["Auth:ApiKeys:0:Scopes:1"] = "work:write",
                            ["RateLimit:PermitPerMinute"] = "3",
                        }
                    )
            );
        }
    }

    private readonly Factory _factory;

    public HardeningTests(Factory f) => _factory = f;

    [Fact]
    public async Task LongDescription_Returns400()
    {
        var client = _factory.CreateClient();
        var body = $"{{\"title\":\"t\",\"description\":\"{new string('a', 20001)}\"}}";
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/work-requests")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("X-Api-Key", Key);
        var res = await client.SendAsync(req);
        Assert.True(
            res.StatusCode == HttpStatusCode.BadRequest,
            await res.Content.ReadAsStringAsync()
        );
    }

    [Fact]
    public async Task ExceedingRateLimit_Returns429WithRetryAfter()
    {
        var client = _factory.CreateClient();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 5; i++)
        {
            var req = new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/work-requests/{Guid.NewGuid()}"
            );
            req.Headers.Add("X-Api-Key", "other-" + Key);
            last = await client.SendAsync(req);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, last!.StatusCode);
        Assert.True(last.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task Live_IsAnonymousAnd200()
    {
        var res = await _factory.CreateClient().GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Ready_WithoutDatabase_Returns503()
    {
        var res = await _factory.CreateClient().GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
    }
}
