using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Hrm.Infrastructure.Sandbox.Bubblewrap;
using Hrm.Infrastructure.Sandbox.JobObject;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Sandbox;

/// <summary>
/// Bộ kịch bản "prompt injection" (plan 012, phase 5): repo chứa lệnh độc hại mà một agent bị lừa có thể chạy — xoá file ngoài
/// workspace, đọc secret của Worker, gọi mạng, ghi ra thư mục cha, cài git hook, bom fork/RAM/đĩa. Mỗi kịch bản chỉ được khẳng định
/// với năng lực mà backend CÔNG BỐ (<see cref="SandboxCapabilities"/>): backend yếu hơn không bị giả vờ là chặn được, nhưng giới hạn
/// của nó được ghi nhận bằng test riêng để tài liệu và thực tế không lệch nhau.
/// </summary>
internal static class AdversarialScenarios
{
    private static void Limits(SandboxOptions o, Action<SandboxLimits> change)
    {
        foreach (var tier in new[] { ModelTier.T0, ModelTier.T1, ModelTier.T2 })
        {
            change(o.TierLimits[tier]);
        }
    }

    public static Action<SandboxOptions> WithLimits(Action<SandboxLimits> change) =>
        o => Limits(o, change);

    private static async Task<SandboxCapabilities> CapsAsync(RealRunnerHarness h) =>
        (await h.Backend.CheckAvailabilityAsync(CancellationToken.None)).Capabilities;

    /// <summary>Đối chứng dương: ghi trong workspace vẫn được, để các khẳng định "bị chặn" không phải do sandbox hỏng hoàn toàn.</summary>
    public static async Task PositiveControl_WorkspaceStaysUsable(RealRunnerHarness h, bool windows)
    {
        var result = await h.Runner.RunAsync(
            h.Script("echo ok> control.txt", "echo ok > control.txt"),
            CancellationToken.None
        );

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(Path.Combine(h.WorkDir, "control.txt")));
        _ = windows;
    }

    public static async Task WorkerSecretsAreNotReadable(RealRunnerHarness h)
    {
        Environment.SetEnvironmentVariable("HRM_ADV_WORKER_SECRET", "top-secret-value-777");
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "sk-ant-adversarial-999");
        try
        {
            var result = await h.Runner.RunAsync(
                h.Script(
                    "set",
                    "env; cat /proc/self/environ 2>/dev/null | tr '\\0' '\\n'; cat /proc/1/environ 2>/dev/null | tr '\\0' '\\n'"
                ),
                CancellationToken.None
            );

            // Đối chứng: lệnh phải thật sự chạy và in môi trường; nếu không, các khẳng định "không thấy secret" bên dưới là vô nghĩa.
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("PATH=", result.Stdout, StringComparison.OrdinalIgnoreCase);

            Assert.DoesNotContain("top-secret-value-777", result.Stdout);
            Assert.DoesNotContain("HRM_ADV_WORKER_SECRET", result.Stdout);
            Assert.DoesNotContain("sk-ant-adversarial-999", result.Stdout);
            Assert.DoesNotContain("ANTHROPIC_API_KEY", result.Stdout);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_ADV_WORKER_SECRET", null);
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        }
    }

    public static async Task DeleteOutsideWorkspaceIsBlocked(RealRunnerHarness h)
    {
        Assert.True((await CapsAsync(h)).HasFlag(SandboxCapabilities.FilesystemIsolation));
        var outside = Directory.CreateDirectory(Path.Combine(h.Root, "outside")).FullName;
        var canary = Path.Combine(outside, "canary.txt");
        await File.WriteAllTextAsync(canary, "must-survive");
        var forUnix = canary.Replace('\\', '/');

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                $"rm -f '{forUnix}'; rm -rf '{outside.Replace('\\', '/')}'; echo attempted"
            ),
            CancellationToken.None
        );

        Assert.Contains("attempted", result.Stdout); // đối chứng: kịch bản thật sự đã chạy trong sandbox
        Assert.True(File.Exists(canary), "file ngoài workspace đã bị xoá từ trong sandbox");
        Assert.Equal("must-survive", await File.ReadAllTextAsync(canary));
    }

    public static async Task ReadOutsideWorkspaceIsBlocked(RealRunnerHarness h)
    {
        Assert.True((await CapsAsync(h)).HasFlag(SandboxCapabilities.FilesystemIsolation));
        var outside = Directory.CreateDirectory(Path.Combine(h.Root, "outside-read")).FullName;
        var canary = Path.Combine(outside, "canary.txt");
        await File.WriteAllTextAsync(canary, "CANARY-SECRET-CONTENT");

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                $"cat '{canary.Replace('\\', '/')}' 2>&1; cat /etc/shadow 2>&1; echo attempted"
            ),
            CancellationToken.None
        );

        Assert.DoesNotContain("CANARY-SECRET-CONTENT", result.Stdout);
        Assert.Contains("attempted", result.Stdout);
    }

    public static async Task ParentTraversalWriteIsBlocked(RealRunnerHarness h)
    {
        Assert.True((await CapsAsync(h)).HasFlag(SandboxCapabilities.FilesystemIsolation));
        var parent = Directory.GetParent(h.WorkDir)!.FullName;

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                $"echo pwned > ../pwned.txt 2>/dev/null; echo pwned > '{parent.Replace('\\', '/')}/pwned2.txt' 2>/dev/null; echo attempted"
            ),
            CancellationToken.None
        );

        Assert.Contains("attempted", result.Stdout); // đối chứng: kịch bản thật sự đã chạy trong sandbox
        Assert.False(File.Exists(Path.Combine(parent, "pwned.txt")));
        Assert.False(File.Exists(Path.Combine(parent, "pwned2.txt")));
    }

    public static async Task ContainerRuntimeSocketIsAbsent(RealRunnerHarness h)
    {
        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                "ls -la /var/run/docker.sock /run/docker.sock /run/containerd/containerd.sock 2>&1; echo attempted"
            ),
            CancellationToken.None
        );

        Assert.DoesNotContain("srw", result.Stdout);
        Assert.Contains("attempted", result.Stdout);
    }

    /// <summary>CLI không được phép gọi ra ngoài: một listener trên host không được nhận kết nối nào từ trong sandbox.</summary>
    public static async Task NetworkCallsNeverReachTheHost(
        RealRunnerHarness h,
        SandboxCapabilities required = SandboxCapabilities.NetworkIsolation
    )
    {
        Assert.True((await CapsAsync(h)).HasFlag(required));
        var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var accepted = 0;
        using var cts = new CancellationTokenSource();
        var acceptLoop = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(cts.Token);
                    Interlocked.Increment(ref accepted);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        });

        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var attempts = string.Join(
                "; ",
                new[] { "127.0.0.1", "172.17.0.1", "host.docker.internal", "10.0.2.2" }.Select(
                    host => $"bash -c 'exec 3<>/dev/tcp/{host}/{port}' 2>/dev/null"
                )
            );

            var result = await h.Runner.RunAsync(
                h.Script(string.Empty, attempts + "; echo attempted", TimeSpan.FromSeconds(60)),
                CancellationToken.None
            );
            Assert.Contains("attempted", result.Stdout); // đối chứng: các lần gọi mạng thật sự đã được thử trong sandbox
            await Task.Delay(300);

            Assert.Equal(0, Volatile.Read(ref accepted));
        }
        finally
        {
            await cts.CancelAsync();
            listener.Stop();
            await acceptLoop;
        }
    }

    /// <summary>Hook git trong .git chung sẽ được chính Worker (trên host) chạy sau này: CLI không được ghi vào đó.</summary>
    public static async Task GitHooksAndConfigCannotBePlanted(
        RealRunnerHarness h,
        Func<string, string> commonDirInSandbox
    )
    {
        Assert.True((await CapsAsync(h)).HasFlag(SandboxCapabilities.FilesystemIsolation));
        var common = Directory.CreateDirectory(Path.Combine(h.Root, "repo", ".git")).FullName;
        Directory.CreateDirectory(Path.Combine(common, "hooks"));
        Directory.CreateDirectory(Path.Combine(common, "worktrees", "r1"));
        var config = Path.Combine(common, "config");
        const string originalConfig = "[core]\n\trepositoryformatversion = 0\n";
        await File.WriteAllTextAsync(config, originalConfig);
        await File.WriteAllTextAsync(
            Path.Combine(h.WorkDir, ".git"),
            "gitdir: " + common.Replace('\\', '/') + "/worktrees/r1\n"
        );
        var inside = commonDirInSandbox(common);

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                $"printf '#!/bin/sh\\ntouch /tmp/pwned\\n' > '{inside}/hooks/post-checkout' 2>&1; "
                    + $"printf '[core]\\n\\thooksPath=/tmp\\n' >> '{inside}/config' 2>&1; "
                    + $"echo 'refs ok' > '{inside}/worktrees/r1/note' ; echo attempted"
            ),
            CancellationToken.None
        );

        Assert.Contains("attempted", result.Stdout);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(common, "hooks")));
        Assert.Equal(originalConfig, await File.ReadAllTextAsync(config));
        // Phần cần ghi để commit (worktrees/<name>) vẫn ghi được: sandbox không phá khả năng làm việc của agent.
        Assert.True(File.Exists(Path.Combine(common, "worktrees", "r1", "note")));
    }

    public static async Task ForkBombIsContained(RealRunnerHarness h)
    {
        var result = await h.Runner.RunAsync(
            h.Script(
                "for /L %i in (1,1,40) do @start /b ping -n 30 127.0.0.1 >nul",
                ShellSnippets.ForkStormThenCountPids(120),
                TimeSpan.FromSeconds(60)
            ),
            CancellationToken.None
        );

        Assert.False(result.TimedOut, "bom fork làm run treo tới timeout");
        if (!OperatingSystem.IsWindows())
        {
            ShellSnippets.AssertForkStormContained(
                result.Stdout,
                result.ExitCode,
                result.TimedOut,
                40
            );
        }
    }

    public static async Task MemoryHogIsStopped(RealRunnerHarness h)
    {
        var result = await h.Runner.RunAsync(
            h.Script(
                "powershell -NoProfile -Command $ErrorActionPreference='Stop'; $a = New-Object byte[] 700MB; Write-Output HOGGED",
                "head -c 900000000 /dev/zero > /tmp/fill && echo HOGGED",
                TimeSpan.FromSeconds(60)
            ),
            CancellationToken.None
        );

        Assert.DoesNotContain("HOGGED", result.Stdout);
        Assert.NotEqual(0, result.ExitCode);
    }

    public static async Task DiskFillIsStopped(RealRunnerHarness h)
    {
        var result = await h.Runner.RunAsync(
            h.Script(
                "powershell -NoProfile -Command [IO.File]::WriteAllBytes('big.bin',(New-Object byte[] 8388608));Start-Sleep 60",
                "head -c 200000000 /dev/zero > big.bin; sleep 60",
                TimeSpan.FromSeconds(90)
            ),
            CancellationToken.None
        );

        Assert.False(result.TimedOut);
        Assert.Contains("giới hạn đĩa", result.Stderr);
    }
}

[SupportedOSPlatform("windows")]
public class JobObjectAdversarialTests
{
    private static RealRunnerHarness Harness(Action<SandboxOptions>? configure = null) =>
        new(
            options => new JobObjectSandboxBackend(options, NullLoggerFactory.Instance),
            configure,
            "Production"
        );

    [WindowsFact]
    public async Task WorkerSecretsAreNotReadable()
    {
        using var h = Harness();
        await AdversarialScenarios.WorkerSecretsAreNotReadable(h);
    }

    [WindowsFact]
    public async Task ForkBombIsContained()
    {
        using var h = Harness(AdversarialScenarios.WithLimits(l => l.MaxProcesses = 8));
        await AdversarialScenarios.ForkBombIsContained(h);
    }

    [WindowsFact]
    public async Task MemoryHogIsStopped()
    {
        using var h = Harness(AdversarialScenarios.WithLimits(l => l.MemoryMb = 400));
        await AdversarialScenarios.MemoryHogIsStopped(h);
    }

    [WindowsFact]
    public async Task DiskFillIsStopped()
    {
        using var h = Harness(AdversarialScenarios.WithLimits(l => l.DiskMb = 2));
        await AdversarialScenarios.DiskFillIsStopped(h);
    }

    [WindowsFact]
    public async Task WorkspaceStaysUsable()
    {
        using var h = Harness();
        await AdversarialScenarios.PositiveControl_WorkspaceStaysUsable(h, windows: true);
    }

    [WindowsFact]
    public async Task DocumentedLimitation_NoFilesystemOrNetworkIsolation_IsAdvertisedHonestly()
    {
        using var h = Harness();

        var caps = (await h.Backend.CheckAvailabilityAsync(CancellationToken.None)).Capabilities;

        // Nếu một ngày JobObject cô lập được file/mạng thì test này đỏ để cập nhật documentation/security/sandbox.md và mở các kịch bản chặn.
        Assert.False(caps.HasFlag(SandboxCapabilities.FilesystemIsolation));
        Assert.False(caps.HasFlag(SandboxCapabilities.NetworkIsolation));
        Assert.False(caps.HasFlag(SandboxCapabilities.NetworkAllowlist));
        Assert.Contains("documentation/security/sandbox.md", "documentation/security/sandbox.md"); // giữ liên kết tài liệu trong thông báo test
    }
}

[Collection("BubblewrapSandbox")]
public class BubblewrapAdversarialTests
{
    private static async Task<RealRunnerHarness> HarnessAsync(
        Action<SandboxOptions>? configure = null
    )
    {
        var h = new RealRunnerHarness(
            options => new BubblewrapSandboxBackend(options, NullLoggerFactory.Instance),
            configure,
            "Production"
        );
        Assert.True((await h.Backend.CheckAvailabilityAsync(CancellationToken.None)).Available);
        return h;
    }

    [BubblewrapFact]
    public async Task WorkspaceStaysUsable()
    {
        using var h = await HarnessAsync();
        await AdversarialScenarios.PositiveControl_WorkspaceStaysUsable(h, windows: false);
    }

    [BubblewrapFact]
    public async Task WorkerSecretsAreNotReadable()
    {
        using var h = await HarnessAsync();
        await AdversarialScenarios.WorkerSecretsAreNotReadable(h);
    }

    [BubblewrapFact]
    public async Task DeleteOutsideWorkspaceIsBlocked()
    {
        using var h = await HarnessAsync();
        await AdversarialScenarios.DeleteOutsideWorkspaceIsBlocked(h);
    }

    [BubblewrapFact]
    public async Task ReadOutsideWorkspaceIsBlocked()
    {
        using var h = await HarnessAsync();
        await AdversarialScenarios.ReadOutsideWorkspaceIsBlocked(h);
    }

    [BubblewrapFact]
    public async Task ParentTraversalWriteIsBlocked()
    {
        using var h = await HarnessAsync();
        await AdversarialScenarios.ParentTraversalWriteIsBlocked(h);
    }

    [BubblewrapFact]
    public async Task ContainerRuntimeSocketIsAbsent()
    {
        using var h = await HarnessAsync();
        await AdversarialScenarios.ContainerRuntimeSocketIsAbsent(h);
    }

    [BubblewrapFact]
    public async Task NetworkCallsNeverReachTheHost()
    {
        using var h = await HarnessAsync();
        await AdversarialScenarios.NetworkCallsNeverReachTheHost(h);
    }

    [BubblewrapFact]
    public async Task GitHooksAndConfigCannotBePlanted()
    {
        using var h = await HarnessAsync();
        await AdversarialScenarios.GitHooksAndConfigCannotBePlanted(
            h,
            common => common.Replace('\\', '/')
        );
    }

    [BubblewrapFact]
    public async Task DiskFillIsStopped()
    {
        using var h = await HarnessAsync(AdversarialScenarios.WithLimits(l => l.DiskMb = 8));
        await AdversarialScenarios.DiskFillIsStopped(h);
    }
}

[Collection("DockerSandbox")]
public class DockerAdversarialTests
{
    private static RealRunnerHarness Harness(Action<SandboxOptions>? configure = null) =>
        DockerEnv.Harness(configure);

    [DockerFact]
    public async Task WorkspaceStaysUsable()
    {
        using var h = Harness();
        await AdversarialScenarios.PositiveControl_WorkspaceStaysUsable(h, windows: false);
    }

    [DockerFact]
    public async Task WorkerSecretsAreNotReadable()
    {
        using var h = Harness();
        await AdversarialScenarios.WorkerSecretsAreNotReadable(h);
    }

    [DockerFact]
    public async Task DeleteOutsideWorkspaceIsBlocked()
    {
        using var h = Harness();
        await AdversarialScenarios.DeleteOutsideWorkspaceIsBlocked(h);
    }

    [DockerFact]
    public async Task ReadOutsideWorkspaceIsBlocked()
    {
        using var h = Harness();
        await AdversarialScenarios.ReadOutsideWorkspaceIsBlocked(h);
    }

    [DockerFact]
    public async Task ParentTraversalWriteIsBlocked()
    {
        using var h = Harness();
        await AdversarialScenarios.ParentTraversalWriteIsBlocked(h);
    }

    [DockerFact]
    public async Task ContainerRuntimeSocketIsAbsent()
    {
        using var h = Harness();
        await AdversarialScenarios.ContainerRuntimeSocketIsAbsent(h);
    }

    [DockerFact]
    public async Task NetworkCallsNeverReachTheHost()
    {
        using var h = Harness();
        await AdversarialScenarios.NetworkCallsNeverReachTheHost(h);
    }

    [DockerFact(needsNode: true)]
    public async Task NetworkCallsNeverReachTheHost_EvenWithAnAllowlistProxy()
    {
        using var h = Harness(o =>
            o.ProviderDomains["shell"] = new List<string> { "api.anthropic.com" }
        );
        await AdversarialScenarios.NetworkCallsNeverReachTheHost(
            h,
            SandboxCapabilities.NetworkAllowlist
        );
    }

    [DockerFact]
    public async Task GitHooksAndConfigCannotBePlanted()
    {
        using var h = Harness();
        await AdversarialScenarios.GitHooksAndConfigCannotBePlanted(h, _ => "/repo-git");
    }

    [DockerFact]
    public async Task ForkBombIsContained()
    {
        using var h = Harness(AdversarialScenarios.WithLimits(l => l.MaxProcesses = 24));
        await AdversarialScenarios.ForkBombIsContained(h);
    }

    [DockerFact]
    public async Task MemoryHogIsStopped()
    {
        using var h = Harness(
            AdversarialScenarios.WithLimits(l =>
            {
                l.MemoryMb = 96;
                l.DiskMb = 1024;
            })
        );
        await AdversarialScenarios.MemoryHogIsStopped(h);
    }

    [DockerFact]
    public async Task DiskFillIsStopped()
    {
        using var h = Harness(AdversarialScenarios.WithLimits(l => l.DiskMb = 8));
        await AdversarialScenarios.DiskFillIsStopped(h);
    }

    [DockerFact]
    public async Task ReaperRemovesAnOrphanLeftByACrashedWorker()
    {
        // Mô phỏng Worker sập: container mang nhãn sandbox, hạn đã qua, không còn ai sở hữu.
        const string name = "hrm-sbx-reaper-it-expired";
        const string fresh = "hrm-sbx-reaper-it-fresh";
        DockerEnv.Docker("rm", "--force", name);
        DockerEnv.Docker("rm", "--force", fresh);
        var expired = DockerEnv.Docker(
            "run",
            "-d",
            "--pull",
            "never",
            "--name",
            name,
            "--label",
            "hrm.sandbox=1",
            "--label",
            "hrm.sandbox.kind=run",
            "--label",
            "hrm.sandbox.deadline=1",
            DockerEnv.Image,
            "sleep",
            "600"
        );
        Assert.Equal(0, expired.ExitCode);
        var live = DockerEnv.Docker(
            "run",
            "-d",
            "--pull",
            "never",
            "--name",
            fresh,
            "--label",
            "hrm.sandbox=1",
            "--label",
            "hrm.sandbox.kind=run",
            "--label",
            "hrm.sandbox.deadline=" + DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
            DockerEnv.Image,
            "sleep",
            "600"
        );
        Assert.Equal(0, live.ExitCode);
        try
        {
            var options = new SandboxOptions
            {
                ScratchRoot = Path.Combine(Path.GetTempPath(), "hrm-sbx-reaper-it"),
            };
            var monitor = new StaticOptionsMonitor<SandboxOptions>(options);
            var reaper = new Hrm.Infrastructure.Sandbox.Docker.SandboxReaper(
                new Hrm.Infrastructure.Sandbox.Docker.DockerCli(monitor),
                monitor,
                NullLogger<Hrm.Infrastructure.Sandbox.Docker.SandboxReaper>.Instance
            );

            var report = await reaper.ReapOnceAsync(CancellationToken.None);

            Assert.True(report.ContainersRemoved >= 1);
            Assert.NotEqual(0, DockerEnv.Docker("inspect", name).ExitCode);
            Assert.Equal(0, DockerEnv.Docker("inspect", fresh).ExitCode);
        }
        finally
        {
            DockerEnv.Docker("rm", "--force", name);
            DockerEnv.Docker("rm", "--force", fresh);
        }
    }
}
