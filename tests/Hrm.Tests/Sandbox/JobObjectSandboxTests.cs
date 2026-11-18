using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Hrm.Infrastructure.Sandbox.JobObject;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Sandbox;

[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Bỏ qua: chỉ chạy trên Windows (Job Object)";
        }
    }
}

[SupportedOSPlatform("windows")]
public class WindowsJobTests
{
    private static Process StartPing(int seconds = 40)
    {
        var psi = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add($"ping -n {seconds} 127.0.0.1 >nul");
        return Process.Start(psi)!;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return condition();
    }

    private static bool IsPing(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return string.Equals(p.ProcessName, "PING", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsGone(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    [WindowsFact]
    public async Task ActiveProcessLimit_RejectsProcessesBeyondTheLimit()
    {
        using var job = new WindowsJob();
        job.Configure(memoryMb: 512, maxProcesses: 16, cpu: 1);
        using var first = StartPing();
        using var second = StartPing();
        try
        {
            job.Assign(first); // cmd.exe
            Assert.True(
                await WaitUntilAsync(() => job.ProcessIds().Any(IsPing), 20_000),
                "ping con phải vào job cùng cmd"
            );
            // Đặt trần = 1 trong khi job đã có >= 2 process (cmd + ping; conhost có thể xuất hiện chớp nhoáng): process
            // thứ hai phải bị từ chối bất kể số process phụ trợ tại thời điểm đó.
            job.Configure(memoryMb: 512, maxProcesses: 1, cpu: 1);

            var ex = Assert.Throws<Win32Exception>(() => job.Assign(second));
            Assert.NotEqual(0, ex.NativeErrorCode);
            Assert.True(job.ProcessIds().Count <= 3);
        }
        finally
        {
            job.Terminate();
            try
            {
                second.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
        }
    }

    [WindowsFact]
    public async Task Dispose_KillsTheWholeTree_IncludingGrandchildren()
    {
        var job = new WindowsJob();
        job.Configure(memoryMb: 512, maxProcesses: 16, cpu: 1);
        using var root = StartPing(60);
        job.Assign(root);
        Assert.True(await WaitUntilAsync(() => job.ProcessIds().Count >= 2));
        var ids = job.ProcessIds().ToList();

        job.Dispose();

        foreach (var id in ids)
        {
            Assert.True(
                await WaitUntilAsync(() => IsGone(id), 5000),
                $"pid {id} vẫn sống sau khi đóng job"
            );
        }
    }

    [WindowsFact]
    public async Task Terminate_KillsEverythingImmediately()
    {
        using var job = new WindowsJob();
        job.Configure(memoryMb: 512, maxProcesses: 16, cpu: 1);
        using var root = StartPing(60);
        job.Assign(root);
        Assert.True(await WaitUntilAsync(() => job.ProcessIds().Count >= 2));
        var ids = job.ProcessIds().ToList();

        job.Terminate();

        foreach (var id in ids)
        {
            Assert.True(await WaitUntilAsync(() => IsGone(id), 5000));
        }

        Assert.Equal(0, job.Stats().ActiveProcesses);
    }

    [WindowsFact]
    public void Configure_AppliesCpuCapBelowLogicalCoreCount_WithoutError()
    {
        using var job = new WindowsJob();

        job.Configure(memoryMb: 256, maxProcesses: 8, cpu: 0.5);

        Assert.Equal(8, job.ActiveProcessLimit);
        Assert.Equal(256L * 1024 * 1024, job.JobMemoryLimitBytes);
    }
}

[SupportedOSPlatform("windows")]
public class JobObjectSandboxTests
{
    private static RealRunnerHarness Harness(
        Action<SandboxOptions>? configure = null,
        params string[] whitelist
    ) =>
        new(
            options => new JobObjectSandboxBackend(options, NullLoggerFactory.Instance),
            configure,
            "Production",
            false,
            whitelist
        );

    [WindowsFact]
    public async Task Backend_IsAvailableOnWindows_AndAdvertisesOnlyWhatItEnforces()
    {
        var backend = new JobObjectSandboxBackend(
            new StaticOptionsMonitor<SandboxOptions>(new SandboxOptions()),
            NullLoggerFactory.Instance
        );

        var availability = await backend.CheckAvailabilityAsync(CancellationToken.None);

        Assert.True(availability.Available, availability.Detail);
        Assert.True(availability.Capabilities.HasFlag(SandboxCapabilities.ProcessLimit));
        Assert.True(availability.Capabilities.HasFlag(SandboxCapabilities.MemoryLimit));
        Assert.True(availability.Capabilities.HasFlag(SandboxCapabilities.KillTreeOnDispose));
        Assert.False(availability.Capabilities.HasFlag(SandboxCapabilities.FilesystemIsolation));
        Assert.False(availability.Capabilities.HasFlag(SandboxCapabilities.NetworkIsolation));
        Assert.False(backend.IsUnsandboxed);
        Assert.Contains("KHÔNG chặn", backend.Limitations);
    }

    [WindowsFact]
    public async Task Run_CapturesOutput_FiltersEnvironment_AndRedirectsTemp()
    {
        Environment.SetEnvironmentVariable("HRM_SBX_JO_LEAK", "leak-value");
        Environment.SetEnvironmentVariable("HRM_SBX_JO_KEY", "key-value");
        try
        {
            using var h = Harness(null, "HRM_SBX_JO_KEY");

            var result = await h.Runner.RunAsync(h.Script("set", "env"), CancellationToken.None);

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("HRM_SBX_JO_LEAK", result.Stdout);
            Assert.Contains("HRM_SBX_JO_KEY=key-value", result.Stdout);
            Assert.Contains("tmp-", result.Stdout);
            Assert.Contains(
                Path.Combine(h.Root, "scratch"),
                result.Stdout,
                StringComparison.OrdinalIgnoreCase
            );
            Assert.False(
                Directory.Exists(Path.Combine(h.Root, "scratch"))
                    && Directory.EnumerateDirectories(Path.Combine(h.Root, "scratch")).Any(),
                "thư mục TEMP riêng của run phải được xoá"
            );
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_SBX_JO_LEAK", null);
            Environment.SetEnvironmentVariable("HRM_SBX_JO_KEY", null);
        }
    }

    [WindowsFact]
    public async Task Timeout_KillsTreeQuickly()
    {
        using var h = Harness();
        var sw = Stopwatch.StartNew();

        var result = await h.Runner.RunAsync(
            h.Script("ping -n 60 127.0.0.1 >nul", string.Empty, TimeSpan.FromMilliseconds(800)),
            CancellationToken.None
        );

        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"took {sw.Elapsed}");
    }

    [WindowsFact]
    public async Task Cancellation_KillsAndThrows()
    {
        using var h = Harness();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            h.Runner.RunAsync(
                h.Script("ping -n 60 127.0.0.1 >nul", string.Empty, TimeSpan.FromSeconds(60)),
                cts.Token
            )
        );
    }

    [WindowsFact]
    public async Task MemoryLimit_StopsARunThatCommitsTooMuch()
    {
        using var h = Harness(o =>
        {
            foreach (var limits in o.TierLimits.Values)
            {
                limits.MemoryMb = 400;
            }
        });
        const string script =
            "powershell -NoProfile -Command $ErrorActionPreference='Stop'; $a = New-Object byte[] 700MB; Write-Output ALLOCATED";

        var result = await h.Runner.RunAsync(
            h.Script(script, string.Empty, TimeSpan.FromSeconds(60)),
            CancellationToken.None
        );

        Assert.DoesNotContain("ALLOCATED", result.Stdout);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("giới hạn RAM", result.Stderr);
    }

    [WindowsFact]
    public async Task MemoryLimit_AllowsARunWithinTheLimit()
    {
        using var h = Harness(o =>
        {
            foreach (var limits in o.TierLimits.Values)
            {
                limits.MemoryMb = 1024;
            }
        });

        var result = await h.Runner.RunAsync(
            h.Script(
                "powershell -NoProfile -Command $a = New-Object byte[] 50MB; Write-Output ALLOCATED",
                string.Empty,
                TimeSpan.FromSeconds(60)
            ),
            CancellationToken.None
        );

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("ALLOCATED", result.Stdout);
    }

    [WindowsFact]
    public async Task ProcessLimit_TerminatesProcessesBeyondTheLimit()
    {
        var options = new SandboxOptions
        {
            ScratchRoot = Path.Combine(
                Path.GetTempPath(),
                "hrm-sbx-jo-" + Guid.NewGuid().ToString("N")
            ),
        };
        var sandbox = new JobObjectSandbox(
            new StaticOptionsMonitor<SandboxOptions>(options),
            NullLogger.Instance
        );
        var workDir = Directory.CreateDirectory(Path.Combine(options.ScratchRoot, "ws")).FullName;
        var policy = new SandboxPolicy(
            "t",
            1,
            512,
            60,
            3,
            512,
            SandboxNetworkPolicy.None,
            Array.Empty<SandboxMount>(),
            Array.Empty<SandboxEnvVar>()
        );
        var spec = new SandboxSpec("jo-proc-limit", new SandboxWorkspace(workDir), policy);
        try
        {
            await sandbox.PrepareAsync(spec, CancellationToken.None);
            var script =
                string.Join(" & ", Enumerable.Repeat("start /b ping -n 20 127.0.0.1 >nul", 6))
                + " & ping -n 3 127.0.0.1 >nul";

            await sandbox.RunAsync(
                new SandboxCommand("cmd.exe", new[] { "/c", script }, null, 100_000),
                CancellationToken.None
            );

            var stats = sandbox.LastStats!;
            // Process thứ 4 trở đi bị chặn: tổng số process từng vào job vượt số đang sống và không bao giờ có hơn 3 sống cùng lúc.
            Assert.True(
                stats.TotalProcesses > stats.ActiveProcesses || stats.TerminatedProcesses >= 1,
                $"không process nào bị chặn bởi giới hạn: {stats}"
            );
            Assert.True(stats.ActiveProcesses <= 3, $"vượt giới hạn: {stats}");
        }
        finally
        {
            await sandbox.DisposeAsync();
            try
            {
                Directory.Delete(options.ScratchRoot, recursive: true);
            }
            catch (IOException) { }
        }
    }

    [WindowsFact]
    public async Task OrphanedGrandchildren_AreKilledWhenTheRunEnds()
    {
        var options = new SandboxOptions
        {
            ScratchRoot = Path.Combine(
                Path.GetTempPath(),
                "hrm-sbx-jo-" + Guid.NewGuid().ToString("N")
            ),
        };
        var sandbox = new JobObjectSandbox(
            new StaticOptionsMonitor<SandboxOptions>(options),
            NullLogger.Instance
        );
        var workDir = Directory.CreateDirectory(Path.Combine(options.ScratchRoot, "ws")).FullName;
        var policy = new SandboxPolicy(
            "t",
            1,
            512,
            60,
            16,
            512,
            SandboxNetworkPolicy.None,
            Array.Empty<SandboxMount>(),
            Array.Empty<SandboxEnvVar>()
        );
        try
        {
            await sandbox.PrepareAsync(
                new SandboxSpec("jo-orphan", new SandboxWorkspace(workDir), policy),
                CancellationToken.None
            );

            var result = await sandbox.RunAsync(
                new SandboxCommand(
                    "cmd.exe",
                    new[] { "/c", "start /b ping -n 120 127.0.0.1 >nul" },
                    null,
                    100_000
                ),
                CancellationToken.None
            );

            Assert.Equal(0, result.ExitCode);
            Assert.True(
                sandbox.LastStats!.ActiveProcesses >= 1,
                "ping mồ côi phải đang sống lúc process chính thoát"
            );

            var deadline = Environment.TickCount64 + 5000;
            while (sandbox.ActiveProcessIds().Count > 0 && Environment.TickCount64 < deadline)
            {
                await Task.Delay(50);
            }

            Assert.Empty(sandbox.ActiveProcessIds());
        }
        finally
        {
            await sandbox.DisposeAsync();
            try
            {
                Directory.Delete(options.ScratchRoot, recursive: true);
            }
            catch (IOException) { }
        }
    }

    [WindowsFact]
    public async Task DiskQuota_KillsRunThatWritesTooMuch()
    {
        using var h = Harness(o =>
        {
            foreach (var limits in o.TierLimits.Values)
            {
                limits.DiskMb = 1;
            }
        });
        const string script =
            "powershell -NoProfile -Command [IO.File]::WriteAllBytes('big.bin',(New-Object byte[] 4194304));Start-Sleep 60";
        var sw = Stopwatch.StartNew();

        var result = await h.Runner.RunAsync(
            h.Script(script, string.Empty, TimeSpan.FromSeconds(60)),
            CancellationToken.None
        );

        Assert.False(result.TimedOut);
        Assert.Contains("giới hạn đĩa", result.Stderr);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"took {sw.Elapsed}");
    }
}
