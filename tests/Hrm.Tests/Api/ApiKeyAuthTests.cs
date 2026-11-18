using System.Net;
using System.Security.Cryptography;
using System.Text;
using Hrm.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Api;

public sealed class ApiKeyAuthTests : IClassFixture<ApiKeyAuthTests.Factory>
{
    private const string ReadKey = "read-key";
    private const string FullKey = "full-key";
    private const string ReviewerKey = "reviewer-key";

    public sealed class Factory : WebApplicationFactory<AI_Tool_Management.Program>
    {
        protected override void ConfigureWebHost(
            Microsoft.AspNetCore.Hosting.IWebHostBuilder builder
        )
        {
            builder.ConfigureServices(s =>
            {
                var dbName = Guid.NewGuid().ToString();
                foreach (
                    var d in s.Where(x =>
                            x.ServiceType == typeof(DbContextOptions<AppDbContext>)
                            || x.ServiceType == typeof(DbContextOptions)
                        )
                        .ToList()
                )
                    s.Remove(d);
                s.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
            });
            builder.ConfigureAppConfiguration(
                (_, cfg) =>
                    cfg.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Auth:ApiKeys:0:Name"] = "reader",
                            ["Auth:ApiKeys:0:KeyHash"] = Hash(ReadKey),
                            ["Auth:ApiKeys:0:Scopes:0"] = "work:read",
                            ["Auth:ApiKeys:1:Name"] = "full",
                            ["Auth:ApiKeys:1:KeyHash"] = Hash(FullKey),
                            ["Auth:ApiKeys:1:Scopes:0"] = "work:read",
                            ["Auth:ApiKeys:1:Scopes:1"] = "work:write",
                            ["Auth:ApiKeys:1:Scopes:2"] = "search:read",
                            ["Auth:ApiKeys:2:Name"] = "reviewer",
                            ["Auth:ApiKeys:2:KeyHash"] = Hash(ReviewerKey),
                            ["Auth:ApiKeys:2:Scopes:0"] = "work:approve",
                        }
                    )
            );
        }
    }

    private static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();

    private readonly Factory _factory;

    public ApiKeyAuthTests(Factory factory) => _factory = factory;

    private async Task<HttpStatusCode> GetAsync(string path, string? key)
    {
        var client = _factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }
        );
        var req = new HttpRequestMessage(HttpMethod.Get, path);
        if (key is not null)
            req.Headers.Add("X-Api-Key", key);
        return (await client.SendAsync(req)).StatusCode;
    }

    private static string WorkPath => $"/api/work-requests/{Guid.NewGuid()}";

    [Fact]
    public async Task NoKey_Returns401() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync(WorkPath, null));

    [Fact]
    public async Task WrongKey_Returns401() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync(WorkPath, "nope"));

    [Fact]
    public async Task ValidKey_WithScope_Returns2xx() =>
        Assert.Equal(HttpStatusCode.NotFound, await GetAsync(WorkPath, ReadKey)); // authorised; unknown id

    [Fact]
    public async Task ValidKey_List_Returns200() =>
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/api/work-requests", ReadKey));

    [Fact]
    public async Task CreatePermissionDoesNotGrantApprovalPermission()
    {
        var client = _factory.CreateClient();
        using var req = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/work-requests/" + Guid.NewGuid() + "/approve"
        )
        {
            Content = System.Net.Http.Json.JsonContent.Create(
                new { expectedHash = new string('a', 64) }
            ),
        };
        req.Headers.Add("X-Api-Key", FullKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task ExplicitApprovalScopeReachesTenantScopedResourceCheck()
    {
        var client = _factory.CreateClient();
        using var req = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/work-requests/" + Guid.NewGuid() + "/approve"
        )
        {
            Content = System.Net.Http.Json.JsonContent.Create(
                new { expectedHash = new string('a', 64) }
            ),
        };
        req.Headers.Add("X-Api-Key", ReviewerKey);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task ValidKey_MissingScope_Returns403()
    {
        var client = _factory.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/code-search/query")
        {
            Content = new StringContent("{\"query\":\"x\"}", Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("X-Api-Key", ReadKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(req)).StatusCode);
    }
}
