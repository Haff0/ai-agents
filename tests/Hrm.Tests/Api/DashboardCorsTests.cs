using System.Net;
using System.Security.Cryptography;
using System.Text;
using Hrm.Api.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Hrm.Tests.Api;

/// <summary>Plan 009 phase 4: CORS chỉ cho origin dashboard đã cấu hình, mặc định tắt, không credentials.</summary>
public sealed class DashboardCorsTests
{
    private const string Key = "cors-key";
    private const string Dashboard = "https://dashboard.example";

    private sealed class Factory(params (string Key, string Value)[] settings)
        : WebApplicationFactory<AI_Tool_Management.Program>
    {
        protected override void ConfigureWebHost(
            Microsoft.AspNetCore.Hosting.IWebHostBuilder builder
        ) =>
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
                        }.Concat(
                            settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))
                        )
                    )
            );
    }

    private static HttpRequestMessage Preflight(string origin) =>
        new(HttpMethod.Options, "/api/v1/work-requests")
        {
            Headers =
            {
                { "Origin", origin },
                { "Access-Control-Request-Method", "GET" },
                {
                    "Access-Control-Request-Headers",
                    "x-api-key,x-project-id,x-hrm-contract-version,authorization"
                },
            },
        };

    [Fact]
    public async Task Configured_origin_gets_a_preflight_answer_with_only_the_needed_headers_and_no_credentials()
    {
        await using var factory = new Factory(("Cors:AllowedOrigins:0", Dashboard + "/"));
        using var client = factory.CreateClient();
        using var res = await client.SendAsync(Preflight(Dashboard));

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal(
            Dashboard,
            Assert.Single(res.Headers.GetValues("Access-Control-Allow-Origin"))
        );
        var allowed = string.Join(",", res.Headers.GetValues("Access-Control-Allow-Headers"))
            .ToLowerInvariant();
        Assert.Contains("x-api-key", allowed);
        Assert.Contains("x-project-id", allowed);
        Assert.Contains("authorization", allowed);
        Assert.False(res.Headers.Contains("Access-Control-Allow-Credentials"));

        using var get = new HttpRequestMessage(HttpMethod.Get, "/api/v1/version")
        {
            Headers = { { "Origin", Dashboard } },
        };
        using var actual = await client.SendAsync(get);
        Assert.Equal(
            Dashboard,
            Assert.Single(actual.Headers.GetValues("Access-Control-Allow-Origin"))
        );
        Assert.Contains(
            "Retry-After",
            string.Join(",", actual.Headers.GetValues("Access-Control-Expose-Headers"))
        );
    }

    [Fact]
    public async Task Other_origins_and_the_default_configuration_get_no_cors_headers()
    {
        await using (var configured = new Factory(("Cors:AllowedOrigins:0", Dashboard)))
        {
            using var client = configured.CreateClient();
            using var res = await client.SendAsync(Preflight("https://evil.example"));
            Assert.False(res.Headers.Contains("Access-Control-Allow-Origin"));
        }

        await using var defaults = new Factory();
        using var defaultClient = defaults.CreateClient();
        using var preflight = await defaultClient.SendAsync(Preflight(Dashboard));
        Assert.False(preflight.Headers.Contains("Access-Control-Allow-Origin"));
        using var get = new HttpRequestMessage(HttpMethod.Get, "/api/v1/version")
        {
            Headers = { { "Origin", Dashboard } },
        };
        using var res2 = await defaultClient.SendAsync(get);
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        Assert.False(res2.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("dashboard.example")]
    [InlineData("ftp://dashboard.example")]
    [InlineData("https://dashboard.example/app")]
    [InlineData("https://user:pw@dashboard.example")]
    public void Invalid_origins_are_rejected(string origin)
    {
        Assert.Throws<InvalidOperationException>(() => DashboardCors.Parse([origin]));
    }

    [Fact]
    public void Origins_are_normalised_and_deduplicated()
    {
        Assert.Equal(
            new[] { "https://a.example", "http://localhost:4200" },
            DashboardCors.Parse([
                "https://A.example/",
                "https://a.example",
                " http://localhost:4200 ",
                "",
            ])
        );
    }

    [Fact]
    public async Task An_invalid_origin_stops_the_api_at_startup()
    {
        await using var factory = new Factory(("Cors:AllowedOrigins:0", "*"));
        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("Cors:AllowedOrigins", error.ToString());
    }
}
