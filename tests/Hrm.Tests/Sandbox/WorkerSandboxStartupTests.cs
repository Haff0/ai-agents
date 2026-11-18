using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Hrm.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hrm.Tests.Sandbox;

/// <summary>Worker thật (hosted service đăng ký trước consumer) phải từ chối khởi động khi sandbox không hợp lệ.</summary>
public class WorkerSandboxStartupTests
{
    private static IHost BuildHost(
        SandboxOptions options,
        string environment,
        params ISandboxBackend[] backends
    )
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<ISandboxEnvironment>(new SandboxEnvironment(environment));
        builder.Services.AddSingleton<Microsoft.Extensions.Options.IOptionsMonitor<SandboxOptions>>(
            new StaticOptionsMonitor<SandboxOptions>(options)
        );
        foreach (var backend in backends)
        {
            builder.Services.AddSingleton<ISandboxBackend>(backend);
        }

        builder.Services.AddSingleton<SandboxBackendSelector>();
        builder.Services.AddSingleton<SandboxStartupGuard>();
        builder.Services.AddHostedService<SandboxStartupCheck>();
        return builder.Build();
    }

    [Fact]
    public async Task Production_WithNoSandbox_HostRefusesToStart()
    {
        using var host = BuildHost(
            new SandboxOptions { Backend = "None" },
            "Production",
            new FakeBackend(SandboxBackendNames.None, unsandboxed: true)
        );

        var ex = await Assert.ThrowsAsync<SandboxPolicyViolationException>(() => host.StartAsync());

        Assert.Contains("production", ex.Message);
    }

    [Fact]
    public async Task Production_WithoutAnyUsableBackend_HostRefusesToStart()
    {
        using var host = BuildHost(
            new SandboxOptions(),
            "Production",
            new FakeBackend(SandboxBackendNames.Docker, available: false)
        );

        await Assert.ThrowsAsync<SandboxUnavailableException>(() => host.StartAsync());
    }

    [Fact]
    public async Task Production_WithRealBackend_HostStarts()
    {
        using var host = BuildHost(
            new SandboxOptions { Backend = "Docker" },
            "Production",
            new FakeBackend(
                SandboxBackendNames.Docker,
                capabilities: SandboxCapabilities.FilesystemIsolation
            )
        );

        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task Development_NoSandbox_HostStarts()
    {
        using var host = BuildHost(
            new SandboxOptions { Backend = "None" },
            "Development",
            new FakeBackend(SandboxBackendNames.None, unsandboxed: true)
        );

        await host.StartAsync();
        await host.StopAsync();
    }
}
