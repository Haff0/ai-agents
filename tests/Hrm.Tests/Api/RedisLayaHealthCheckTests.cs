using Hrm.Api.Health;
using Hrm.Application.Abstractions.Laya;
using Hrm.Infrastructure.Laya;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace Hrm.Tests.Api;

public class RedisLayaHealthCheckTests
{
    private sealed class StubLaya(bool healthy) : ILayaClient
    {
        public Task<LayaAskResponse?> AskAsync(LayaAskRequest request, CancellationToken ct) =>
            Task.FromResult<LayaAskResponse?>(null);

        public Task<bool> IsHealthyAsync(CancellationToken ct) => Task.FromResult(healthy);
    }

    private static RedisHealthCheck MakeRedis(Dictionary<string, string?> values) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    private static LayaHealthCheck MakeLaya(bool enabled, bool healthy) =>
        new(new StubLaya(healthy), Options.Create(new LayaOptions { Enabled = enabled }));

    private static HealthCheckContext Degraded() =>
        new()
        {
            Registration = new HealthCheckRegistration(
                "x",
                _ => throw new NotSupportedException(),
                HealthStatus.Degraded,
                null
            ),
        };

    [Fact]
    public async Task Redis_NotConfigured_IsHealthy()
    {
        var r = await MakeRedis(new()).CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, r.Status);
    }

    [Fact]
    public async Task Redis_Unreachable_UsesFailureStatus()
    {
        var r = await MakeRedis(new() { ["Redis:Host"] = "127.0.0.1", ["Redis:Port"] = "1" })
            .CheckHealthAsync(Degraded());
        Assert.Equal(HealthStatus.Degraded, r.Status);
    }

    [Fact]
    public async Task Laya_Disabled_IsHealthy()
    {
        var r = await MakeLaya(false, false).CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, r.Status);
    }

    [Fact]
    public async Task Laya_EnabledAndDown_UsesFailureStatus()
    {
        var r = await MakeLaya(true, false).CheckHealthAsync(Degraded());
        Assert.Equal(HealthStatus.Degraded, r.Status);
    }

    [Fact]
    public async Task Laya_EnabledAndUp_IsHealthy()
    {
        var r = await MakeLaya(true, true).CheckHealthAsync(Degraded());
        Assert.Equal(HealthStatus.Healthy, r.Status);
    }
}

public class AiCliHealthCheckTests
{
    private static AiCliHealthCheck Make(string cli, string executable)
    {
        var opts = new ConnectAI.Cli.AiCliOptions();
        opts.Providers[cli] = new ConnectAI.Cli.AiCliProviderOptions { Executable = executable };
        return new AiCliHealthCheck(cli, new StaticMonitor(opts));
    }

    private sealed class StaticMonitor(ConnectAI.Cli.AiCliOptions value)
        : IOptionsMonitor<ConnectAI.Cli.AiCliOptions>
    {
        public ConnectAI.Cli.AiCliOptions CurrentValue => value;

        public ConnectAI.Cli.AiCliOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<ConnectAI.Cli.AiCliOptions, string?> listener) => null;
    }

    [Fact]
    public async Task MissingExecutable_EventuallyDegraded()
    {
        var check = Make("no-such-cli-xyz", "no-such-cli-xyz-binary");
        var ctx = new HealthCheckContext
        {
            Registration = new HealthCheckRegistration(
                "ai-x",
                _ => throw new NotSupportedException(),
                HealthStatus.Degraded,
                null
            ),
        };

        var first = await check.CheckHealthAsync(ctx);
        Assert.Equal(HealthStatus.Degraded, first.Status); // "checking" hoặc đã có kết quả: đều Degraded, không ném

        HealthCheckResult last = first;
        for (var i = 0; i < 50 && last.Description != "cli not available"; i++)
        {
            await Task.Delay(100);
            last = await check.CheckHealthAsync(ctx);
        }
        Assert.Equal("cli not available", last.Description);
    }
}
