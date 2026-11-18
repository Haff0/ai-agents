using System.Diagnostics;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Sandbox;

/// <summary>NoSandbox (dev): vẫn giữ timeout, huỷ, đầu ra tối đa, env whitelist và đo đĩa như runner plan 001.</summary>
public class NoSandboxRunnerTests
{
    private static RealRunnerHarness Harness(
        Action<SandboxOptions>? configure = null,
        params string[] whitelist
    ) =>
        new(
            options => new NoSandboxBackend(NullLoggerFactory.Instance, options),
            configure,
            "Development",
            false,
            whitelist
        );

    [Fact]
    public async Task Success_CapturesStdoutAndExitCode()
    {
        using var h = Harness();

        var result = await h.Runner.RunAsync(
            h.Script("echo hello-sbx", "echo hello-sbx"),
            CancellationToken.None
        );

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hello-sbx", result.Stdout.Trim());
        Assert.False(result.TimedOut);
    }

    [Fact]
    public async Task WorkerEnvironment_IsNotInherited_OnlyWhitelistAndRequestVars()
    {
        Environment.SetEnvironmentVariable("HRM_SBX_NS_LEAK", "leak-value");
        Environment.SetEnvironmentVariable("HRM_SBX_NS_KEY", "key-value");
        try
        {
            using var h = Harness(null, "HRM_SBX_NS_KEY");
            var env = new Dictionary<string, string> { ["HRM_SBX_NS_REQ"] = "req-value" };

            var result = await h.Runner.RunAsync(
                h.Script("set", "env", env: env),
                CancellationToken.None
            );

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("HRM_SBX_NS_LEAK", result.Stdout);
            Assert.DoesNotContain("leak-value", result.Stdout);
            Assert.Contains("HRM_SBX_NS_KEY=key-value", result.Stdout);
            Assert.Contains("HRM_SBX_NS_REQ=req-value", result.Stdout);
            Assert.Contains("PATH=", result.Stdout, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_SBX_NS_LEAK", null);
            Environment.SetEnvironmentVariable("HRM_SBX_NS_KEY", null);
        }
    }

    [Fact]
    public async Task Timeout_KillsTree_AndReturnsQuickly()
    {
        using var h = Harness();
        var sw = Stopwatch.StartNew();

        var result = await h.Runner.RunAsync(
            h.Script("ping -n 60 127.0.0.1 >nul", "sleep 60", TimeSpan.FromMilliseconds(800)),
            CancellationToken.None
        );

        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Cancellation_KillsAndThrows()
    {
        using var h = Harness();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
        var sw = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            h.Runner.RunAsync(
                h.Script("ping -n 60 127.0.0.1 >nul", "sleep 60", TimeSpan.FromSeconds(60)),
                cts.Token
            )
        );

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task DiskQuota_KillsRunThatWritesTooMuch()
    {
        using var h = Harness(o =>
        {
            foreach (var limits in o.TierLimits.Values)
            {
                limits.DiskMb = 1;
            }
        });
        var windows =
            "powershell -NoProfile -Command [IO.File]::WriteAllBytes('big.bin',(New-Object byte[] 4194304));Start-Sleep 60";
        var unix = "head -c 4194304 /dev/zero > big.bin; sleep 60";
        var sw = Stopwatch.StartNew();

        var result = await h.Runner.RunAsync(
            h.Script(windows, unix, TimeSpan.FromSeconds(60)),
            CancellationToken.None
        );

        Assert.False(result.TimedOut);
        Assert.Contains("giới hạn đĩa", result.Stderr);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task OutputOverLimit_IsTruncated()
    {
        const string line = "0123456789012345678901234567890123456789";
        using var h = Harness();
        var request = h.Script(
            $"for /L %i in (1,1,500) do @echo {line}",
            $"i=0; while [ $i -lt 500 ]; do echo {line}; i=$((i+1)); done"
        );

        h.AiCli.MaxOutputBytes = 1000;
        var result = await h.Runner.RunAsync(request, CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.True(result.Truncated);
        Assert.Equal(1000, result.Stdout.Length);
        Assert.StartsWith(line, result.Stdout);
    }

    [Fact]
    public async Task NoSandbox_IsFlaggedUnsandboxed_AndAdvertisesNoIsolation()
    {
        var backend = new NoSandboxBackend(
            NullLoggerFactory.Instance,
            new StaticOptionsMonitor<SandboxOptions>(new SandboxOptions())
        );

        Assert.True(backend.IsUnsandboxed);
        Assert.Equal(SandboxBackendNames.None, backend.Name);
        var caps = (await backend.CheckAvailabilityAsync(CancellationToken.None)).Capabilities;
        Assert.False(caps.HasFlag(SandboxCapabilities.FilesystemIsolation));
        Assert.False(caps.HasFlag(SandboxCapabilities.NetworkIsolation));
    }
}
