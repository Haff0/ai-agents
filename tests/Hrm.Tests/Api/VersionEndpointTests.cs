using System.Net;
using System.Reflection;
using System.Text.Json;
using Hrm.Api.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Hrm.Tests.Api;

public sealed class VersionEndpointTests
    : IClassFixture<WebApplicationFactory<AI_Tool_Management.Program>>
{
    private readonly WebApplicationFactory<AI_Tool_Management.Program> _factory;

    public VersionEndpointTests(WebApplicationFactory<AI_Tool_Management.Program> factory) =>
        _factory = factory;

    [Fact]
    public async Task Anonymous_version_returns_actual_api_assembly_metadata_without_dependencies_or_secrets()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/api/version");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var expected = typeof(VersionController)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+', 2);
        Assert.Equal(expected[0], json.RootElement.GetProperty("version").GetString());
        Assert.Equal(
            expected.Length == 2 ? expected[1] : null,
            json.RootElement.GetProperty("revision").GetString()
        );
        Assert.Equal(
            new[] { "revision", "version" },
            json.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n)
        );
    }
}
