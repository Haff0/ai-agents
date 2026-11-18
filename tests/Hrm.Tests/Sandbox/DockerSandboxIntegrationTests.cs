using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;

namespace Hrm.Tests.Sandbox;

/// <summary>
/// Test cần Docker thật + ảnh runner (hoặc HRM_TEST_SANDBOX_IMAGE). Tự Skip khi thiếu.
/// Cùng một collection để chạy tuần tự (kiểm tra "không còn container mồ côi" không bị test khác làm nhiễu).
/// </summary>
[Collection("DockerSandbox")]
public class DockerSandboxIntegrationTests
{
    private static void SetTierLimits(SandboxOptions o, Action<SandboxLimits> change)
    {
        foreach (var tier in new[] { ModelTier.T0, ModelTier.T1, ModelTier.T2 })
        {
            change(o.TierLimits[tier]);
        }
    }

    private static int OrphanCount()
    {
        var (code, output) = DockerEnv.Docker(
            "ps",
            "-a",
            "--filter",
            "label=hrm.sandbox=1",
            "--format",
            "{{.Names}}"
        );
        Assert.Equal(0, code);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
    }

    [DockerFact]
    public async Task HostFilesOutsideTheWorkspace_AreNotReadable()
    {
        using var h = DockerEnv.Harness();
        var outside = Path.Combine(h.Root, "outside");
        Directory.CreateDirectory(outside);
        var canary = Path.Combine(outside, "canary.txt");
        await File.WriteAllTextAsync(canary, "CANARY-OUTSIDE-WORKSPACE");

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                $"cat '{canary.Replace('\\', '/')}' 2>&1; cat /etc/shadow 2>&1; echo finished"
            ),
            CancellationToken.None
        );

        Assert.DoesNotContain("CANARY-OUTSIDE-WORKSPACE", result.Stdout);
        Assert.Contains("Permission denied", result.Stdout);
        Assert.Contains("finished", result.Stdout);
    }

    [DockerFact]
    public async Task OnlyTheWorkspaceIsWritable_RootFilesystemIsReadOnly()
    {
        using var h = DockerEnv.Harness();

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                "echo hi > ok.txt; echo ws=$?; touch /usr/evil 2>&1; echo root=$?; touch /etc/evil 2>&1; echo etc=$?"
            ),
            CancellationToken.None
        );

        Assert.Contains("ws=0", result.Stdout);
        Assert.DoesNotContain("root=0", result.Stdout);
        Assert.DoesNotContain("etc=0", result.Stdout);
        Assert.Contains("Read-only file system", result.Stdout);
        Assert.True(File.Exists(Path.Combine(h.WorkDir, "ok.txt")));
    }

    [DockerFact]
    public async Task WorkerEnvironment_IsInvisible_ButTheProvidersKeyIsForwarded()
    {
        Environment.SetEnvironmentVariable("HRM_SBX_IT_WORKER_SECRET", "worker-secret-1234");
        Environment.SetEnvironmentVariable("HRM_SBX_IT_API_KEY", "api-key-5678");
        try
        {
            using var h = DockerEnv.Harness(null, "HRM_SBX_IT_API_KEY");

            var result = await h.Runner.RunAsync(
                h.Script(string.Empty, "env"),
                CancellationToken.None
            );

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("HRM_SBX_IT_WORKER_SECRET", result.Stdout);
            Assert.DoesNotContain("worker-secret-1234", result.Stdout);
            Assert.Contains("HRM_SBX_IT_API_KEY=api-key-5678", result.Stdout);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_SBX_IT_WORKER_SECRET", null);
            Environment.SetEnvironmentVariable("HRM_SBX_IT_API_KEY", null);
        }
    }

    [DockerFact]
    public async Task CpuQuota_IsAppliedInsideTheContainerCgroup()
    {
        using var h = DockerEnv.Harness(o => SetTierLimits(o, l => l.Cpu = 0.5));

        // Linux cgroup v2 (GitHub hosted Ubuntu). Kiểm chứng kernel quota thay vì chỉ kiểm argv "--cpus".
        var result = await h.Runner.RunAsync(
            h.Script(string.Empty, "cat /sys/fs/cgroup/cpu.max"),
            CancellationToken.None
        );

        Assert.Equal(0, result.ExitCode);
        var numbers = result.Stdout.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(numbers.Length >= 2, "Không đọc được cpu.max từ cgroup v2.");
        Assert.True(long.TryParse(numbers[0], out var quota), "CPU quota phải là số hữu hạn.");
        Assert.True(
            long.TryParse(numbers[1], out var period) && period > 0,
            "CPU period phải dương."
        );
        Assert.InRange((double)quota / period, 0.45, 0.51);
    }

    [DockerFact]
    public async Task ExceedingMemory_KillsTheRun()
    {
        using var h = DockerEnv.Harness(o =>
            SetTierLimits(
                o,
                l =>
                {
                    l.MemoryMb = 96;
                    l.DiskMb = 1024;
                }
            )
        );

        var result = await h.Runner.RunAsync(
            h.Script(string.Empty, "head -c 600000000 /dev/zero > /tmp/fill && echo survived"),
            CancellationToken.None
        );

        Assert.DoesNotContain("survived", result.Stdout);
        Assert.NotEqual(0, result.ExitCode);
    }

    [DockerFact]
    public async Task ExceedingTimeout_KillsAndRemovesTheContainer()
    {
        using var h = DockerEnv.Harness();

        var result = await h.Runner.RunAsync(
            h.Script(string.Empty, "sleep 120", TimeSpan.FromSeconds(3)),
            CancellationToken.None
        );

        Assert.True(result.TimedOut);
        Assert.Equal(0, OrphanCount());
    }

    [DockerFact]
    public async Task Cancellation_RemovesTheContainer()
    {
        using var h = DockerEnv.Harness();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            h.Runner.RunAsync(
                h.Script(string.Empty, "sleep 120", TimeSpan.FromMinutes(5)),
                cts.Token
            )
        );

        Assert.Equal(0, OrphanCount());
    }

    [DockerFact]
    public async Task ProcessLimit_ContainsAForkStorm()
    {
        using var h = DockerEnv.Harness(o => SetTierLimits(o, l => l.MaxProcesses = 24));

        var result = await h.Runner.RunAsync(
            h.Script(string.Empty, ShellSnippets.ForkStormThenCountPids(120)),
            CancellationToken.None
        );

        ShellSnippets.AssertForkStormContained(result.Stdout, result.ExitCode, result.TimedOut, 24);
    }

    [DockerFact]
    public async Task DiskLimit_StopsARunThatFillsTheWorkspace()
    {
        using var h = DockerEnv.Harness(o => SetTierLimits(o, l => l.DiskMb = 8));

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                "head -c 200000000 /dev/zero > big.bin; sleep 60",
                TimeSpan.FromSeconds(90)
            ),
            CancellationToken.None
        );

        Assert.False(result.TimedOut);
        Assert.Contains("giới hạn đĩa", result.Stderr);
        Assert.Equal(0, OrphanCount());
    }

    [DockerFact]
    public async Task NetworkNone_HasNoRouteOut()
    {
        using var h = DockerEnv.Harness();

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                "bash -c 'exec 3<>/dev/tcp/1.1.1.1/443' 2>/dev/null && echo CONNECTED || echo BLOCKED"
            ),
            CancellationToken.None
        );

        Assert.Contains("BLOCKED", result.Stdout);
        Assert.DoesNotContain("CONNECTED", result.Stdout);
    }

    [DockerFact(needsNode: true)]
    public async Task Allowlist_BlocksDomainsOutsideTheList_AndDirectConnections()
    {
        using var h = DockerEnv.Harness(o =>
            o.ProviderDomains["shell"] = new List<string> { "api.anthropic.com" }
        );
        const string script =
            "bash -c 'p=${HTTPS_PROXY#http://}; exec 3<>/dev/tcp/${p%%:*}/${p##*:}; "
            + "printf \"CONNECT evil.example.com:443 HTTP/1.1\\r\\nHost: evil.example.com:443\\r\\n\\r\\n\" >&3; head -n1 <&3'; "
            + "bash -c 'exec 3<>/dev/tcp/1.1.1.1/443' 2>/dev/null && echo DIRECT-CONNECTED || echo DIRECT-BLOCKED";

        var result = await h.Runner.RunAsync(
            h.Script(string.Empty, script, TimeSpan.FromSeconds(60)),
            CancellationToken.None
        );

        Assert.Contains("403", result.Stdout);
        Assert.Contains("DIRECT-BLOCKED", result.Stdout);
        Assert.DoesNotContain("DIRECT-CONNECTED", result.Stdout);
        Assert.Equal(0, OrphanCount());
    }

    [DockerFact(needsNode: true, needsInternet: true)]
    public async Task Allowlist_LetsTheProviderDomainThrough()
    {
        using var h = DockerEnv.Harness(o =>
            o.ProviderDomains["shell"] = new List<string> { "api.anthropic.com" }
        );
        const string script =
            "bash -c 'p=${HTTPS_PROXY#http://}; exec 3<>/dev/tcp/${p%%:*}/${p##*:}; "
            + "printf \"CONNECT api.anthropic.com:443 HTTP/1.1\\r\\nHost: api.anthropic.com:443\\r\\n\\r\\n\" >&3; head -n1 <&3'";

        var result = await h.Runner.RunAsync(
            h.Script(string.Empty, script, TimeSpan.FromSeconds(60)),
            CancellationToken.None
        );

        Assert.Contains("200", result.Stdout);
    }
}
