using Hrm.Api.Health;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Hrm.Tests.Api;

public class RabbitMqHealthCheckTests
{
    private static RabbitMqHealthCheck Make(Dictionary<string, string?> values) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public async Task NotConfigured_IsHealthy()
    {
        var r = await Make(new()).CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, r.Status);
    }

    [Fact]
    public async Task Unreachable_IsUnhealthy()
    {
        var r = await Make(new() { ["Rabbit:Host"] = "127.0.0.1", ["Rabbit:Port"] = "1" })
            .CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, r.Status);
    }
}
