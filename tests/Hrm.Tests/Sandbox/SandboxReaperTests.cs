using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Hrm.Infrastructure.Sandbox.Docker;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Sandbox;

public sealed class ManualTimeProvider : TimeProvider
{
    public ManualTimeProvider(DateTimeOffset now) => Now = now;

    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now;
}

public class SandboxReaperTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly string _scratch = Path.Combine(
        Path.GetTempPath(),
        "hrm-sbx-reaper-" + Guid.NewGuid().ToString("N")
    );

    public void Dispose()
    {
        try
        {
            Directory.Delete(_scratch, recursive: true);
        }
        catch (IOException) { }
    }

    private SandboxReaper Reaper(FakeDockerCli docker, Action<SandboxOptions>? configure = null)
    {
        var options = new SandboxOptions { ScratchRoot = _scratch };
        options.Reaper.GraceSeconds = 60;
        options.Reaper.ScratchMaxAgeMinutes = 30;
        configure?.Invoke(options);
        return new SandboxReaper(
            docker,
            new StaticOptionsMonitor<SandboxOptions>(options),
            NullLogger<SandboxReaper>.Instance,
            new ManualTimeProvider(Now)
        );
    }

    private static string Ps(params (string Id, string Name, long? Deadline)[] rows) =>
        string.Join(
            '\n',
            rows.Select(r => $"{r.Id}|{r.Name}|{(r.Deadline?.ToString() ?? string.Empty)}")
        );

    [Fact]
    public async Task RemovesContainersPastDeadlinePlusGrace_AndKeepsTheRest()
    {
        var unix = Now.ToUnixTimeSeconds();
        var docker = new FakeDockerCli(call =>
        {
            if (call[0] == "ps")
            {
                return new DockerCliResult(
                    0,
                    Ps(
                        ("aaa", "hrm-sbx-expired", unix - 600),
                        ("bbb", "hrm-sbx-within-grace", unix - 30),
                        ("ccc", "hrm-sbx-running", unix + 600),
                        ("ddd", "hrm-sbx-nolabel", null)
                    ),
                    string.Empty
                );
            }

            return new DockerCliResult(0, string.Empty, string.Empty);
        });

        var report = await Reaper(docker).ReapOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.ContainersRemoved);
        Assert.True(docker.Called("rm", "--force", "--volumes", "aaa"));
        Assert.False(docker.Called("rm", "--force", "--volumes", "bbb"));
        Assert.False(docker.Called("rm", "--force", "--volumes", "ccc"));
        Assert.False(docker.Called("rm", "--force", "--volumes", "ddd"));
    }

    [Fact]
    public async Task OnlyAsksDockerForResourcesCarryingTheSandboxLabel()
    {
        var docker = new FakeDockerCli();

        await Reaper(docker).ReapOnceAsync(CancellationToken.None);

        Assert.All(
            docker.Calls.Where(c => c[0] == "ps" || (c[0] == "network" && c[1] == "ls")),
            call => Assert.Contains("label=hrm.sandbox=1", call)
        );
    }

    [Fact]
    public async Task RemovesExpiredNetworks_AfterContainers()
    {
        var unix = Now.ToUnixTimeSeconds();
        var docker = new FakeDockerCli(call =>
        {
            if (call[0] == "ps")
            {
                return new DockerCliResult(
                    0,
                    Ps(("c1", "hrm-sbx-proxy-x", unix - 1000)),
                    string.Empty
                );
            }

            if (call[0] == "network" && call[1] == "ls")
            {
                return new DockerCliResult(
                    0,
                    Ps(
                        ("n1", "hrm-sbx-net-x", unix - 1000),
                        ("n2", "hrm-sbx-net-live", unix + 500)
                    ),
                    string.Empty
                );
            }

            return new DockerCliResult(0, string.Empty, string.Empty);
        });

        var report = await Reaper(docker).ReapOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.ContainersRemoved);
        Assert.Equal(1, report.NetworksRemoved);
        var order = docker.Calls.Select(c => string.Join(' ', c.Take(2))).ToList();
        Assert.True(order.IndexOf("rm --force") < order.IndexOf("network rm"));
        Assert.True(docker.Called("network", "rm", "n1"));
        Assert.False(docker.Called("network", "rm", "n2"));
    }

    [Fact]
    public async Task DockerUnavailable_IsReportedNotThrown()
    {
        var docker = new FakeDockerCli(_ => new DockerCliResult(
            -1,
            string.Empty,
            "không chạy được 'docker'"
        ));

        var report = await Reaper(docker).ReapOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Total);
        Assert.NotEmpty(report.Errors);
    }

    [Fact]
    public async Task FailedRemoval_IsReported_AndOtherResourcesStillProcessed()
    {
        var unix = Now.ToUnixTimeSeconds();
        var docker = new FakeDockerCli(call =>
        {
            if (call[0] == "ps")
            {
                return new DockerCliResult(
                    0,
                    Ps(("bad", "a", unix - 900), ("good", "b", unix - 900)),
                    string.Empty
                );
            }

            return call[0] == "rm" && call[3] == "bad"
                ? new DockerCliResult(1, string.Empty, "device busy")
                : new DockerCliResult(0, string.Empty, string.Empty);
        });

        var report = await Reaper(docker).ReapOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.ContainersRemoved);
        Assert.Contains(report.Errors, e => e.Contains("device busy"));
    }

    [Fact]
    public async Task RemovesOldScratchDirectories_KeepsFreshOnes()
    {
        var old = Directory.CreateDirectory(Path.Combine(_scratch, "ws-old"));
        var fresh = Directory.CreateDirectory(Path.Combine(_scratch, "ws-fresh"));
        Directory.SetLastWriteTimeUtc(old.FullName, Now.UtcDateTime.AddHours(-3));
        Directory.SetLastWriteTimeUtc(fresh.FullName, Now.UtcDateTime.AddMinutes(-5));

        var report = await Reaper(new FakeDockerCli()).ReapOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.ScratchRemoved);
        Assert.False(Directory.Exists(old.FullName));
        Assert.True(Directory.Exists(fresh.FullName));
    }
}

public class DockerPathMapperTests
{
    private static readonly List<DockerPathMappingOptions> Mappings = new()
    {
        new()
        {
            WorkerPath = "/workspaces",
            HostPath = "/var/lib/docker/volumes/hrm_workspaces/_data",
        },
        new() { WorkerPath = "/workspaces/special", HostPath = "/mnt/fast" },
    };

    [Theory]
    [InlineData("/workspaces/runs/abc", "/var/lib/docker/volumes/hrm_workspaces/_data/runs/abc")]
    [InlineData("/workspaces", "/var/lib/docker/volumes/hrm_workspaces/_data")]
    [InlineData("/workspaces/special/x", "/mnt/fast/x")]
    [InlineData("/workspaces-other/x", "/workspaces-other/x")]
    [InlineData("/elsewhere/y", "/elsewhere/y")]
    public void Map_UsesLongestPrefixOnDirectoryBoundary(string input, string expected)
    {
        Assert.Equal(expected, DockerPathMapper.Map(input, Mappings));
    }

    [Fact]
    public void Map_WithNoMappings_IsIdentity()
    {
        Assert.Equal("/a/b", DockerPathMapper.Map("/a/b", new List<DockerPathMappingOptions>()));
    }

    [Fact]
    public async Task DockerSandbox_MountsTheMappedHostPaths_ButWatchesTheWorkerPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "hrm-sbx-map-" + Guid.NewGuid().ToString("N"));
        var workDir = Directory.CreateDirectory(Path.Combine(root, "runs", "r1")).FullName;
        try
        {
            var options = new SandboxOptions();
            options.Docker.PathMappings.Add(
                new DockerPathMappingOptions { WorkerPath = root, HostPath = "/host/ws" }
            );
            var runner = new FakeProcessRunner();
            await using var sandbox = new DockerSandbox(
                new FakeDockerCli(),
                new StaticOptionsMonitor<SandboxOptions>(options),
                null,
                NullLogger.Instance,
                processRunner: runner
            );
            var policy = new SandboxPolicy(
                "p",
                1,
                256,
                30,
                32,
                64,
                SandboxNetworkPolicy.None,
                Array.Empty<SandboxMount>(),
                Array.Empty<SandboxEnvVar>()
            );

            await sandbox.PrepareAsync(
                new SandboxSpec("map1", new SandboxWorkspace(workDir), policy),
                CancellationToken.None
            );
            await sandbox.RunAsync(
                new SandboxCommand("claude", Array.Empty<string>(), null, 100),
                CancellationToken.None
            );

            var args = runner.Spec!.Args;
            Assert.Contains("type=bind,source=/host/ws/runs/r1,target=/workspace", args);
            Assert.Equal(new[] { workDir }, runner.Hooks!.DiskWatchDirs);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException) { }
        }
    }
}

public class SandboxCliProbeTests
{
    private static SandboxCliProbe Probe(FakeBackend backend, string? backendName = null)
    {
        var options = new SandboxOptions
        {
            Backend = backendName ?? backend.Name,
            ScratchRoot = Path.Combine(Path.GetTempPath(), "hrm-sbx-probe"),
        };
        var selector = SandboxTestHelpers.Selector(options, "Production", backend);
        return new SandboxCliProbe(selector, new StaticOptionsMonitor<SandboxOptions>(options));
    }

    private static AiCliProviderOptions Provider(string exe = "claude") =>
        new() { Executable = exe };

    [Fact]
    public async Task AppliesOnlyToContainerBackends()
    {
        Assert.True(
            await Probe(new FakeBackend(SandboxBackendNames.Docker))
                .AppliesAsync(CancellationToken.None)
        );
        Assert.False(
            await Probe(new FakeBackend(SandboxBackendNames.JobObject))
                .AppliesAsync(CancellationToken.None)
        );
        Assert.False(
            await Probe(new FakeBackend(SandboxBackendNames.Docker, available: false))
                .AppliesAsync(CancellationToken.None)
        );
    }

    [Fact]
    public async Task RunsVersionCommandInsideTheSandbox_WithNoNetwork()
    {
        var backend = new FakeBackend(
            SandboxBackendNames.Docker,
            factory: () =>
                new FakeSandbox(
                    "Docker",
                    (_, _, _) =>
                        Task.FromResult(
                            new SandboxRunResult(
                                0,
                                "2.1.287 (Claude Code)\n",
                                string.Empty,
                                false,
                                TimeSpan.FromSeconds(1),
                                false
                            )
                        )
                )
        );

        var result = await Probe(backend)
            .ProbeAsync("claude", Provider(), TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.True(result.Available);
        Assert.StartsWith("2.1.287", result.Version);
        var sandbox = Assert.Single(backend.Created);
        Assert.Equal(new[] { "--version" }, sandbox.Command!.Args);
        Assert.Equal(SandboxNetworkMode.None, sandbox.Spec!.Policy.Network.Mode);
        Assert.Empty(sandbox.Spec.Policy.Env);
        Assert.True(sandbox.Disposed);
    }

    [Fact]
    public async Task NonZeroExit_IsUnavailable_WithReason()
    {
        var backend = new FakeBackend(
            SandboxBackendNames.Docker,
            factory: () =>
                new FakeSandbox(
                    "Docker",
                    (_, _, _) =>
                        Task.FromResult(
                            new SandboxRunResult(
                                127,
                                string.Empty,
                                "claude: not found",
                                false,
                                TimeSpan.FromSeconds(1),
                                false
                            )
                        )
                )
        );

        var result = await Probe(backend)
            .ProbeAsync("claude", Provider(), TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.False(result.Available);
        Assert.Contains("127", result.Error);
        Assert.Contains("not found", result.Error);
    }

    [Fact]
    public async Task MissingProviderAndBackendFailure_AreReportedNotThrown()
    {
        var failing = new FakeBackend(
            SandboxBackendNames.Docker,
            factory: () =>
                new FakeSandbox("Docker")
                {
                    PrepareFailure = new InvalidOperationException("daemon down"),
                }
        );

        var missing = await Probe(failing)
            .ProbeAsync("claude", null, TimeSpan.FromSeconds(5), CancellationToken.None);
        var broken = await Probe(failing)
            .ProbeAsync("claude", Provider(), TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.False(missing.Available);
        Assert.False(broken.Available);
        Assert.Contains("daemon down", broken.Error);
    }

    [Fact]
    public async Task CliPreflight_UsesTheSandboxProbe_WhenItApplies()
    {
        var backend = new FakeBackend(
            SandboxBackendNames.Docker,
            factory: () =>
                new FakeSandbox(
                    "Docker",
                    (_, _, _) =>
                        Task.FromResult(
                            new SandboxRunResult(
                                0,
                                "9.9.9\n",
                                string.Empty,
                                false,
                                TimeSpan.FromSeconds(1),
                                false
                            )
                        )
                )
        );
        var ai = new AiCliOptions();
        ai.Providers["claude"] = new AiCliProviderOptions
        {
            Executable = "definitely-not-installed-on-host-xyz",
        };
        var preflight = new CliPreflight(
            new StaticOptionsMonitor<AiCliOptions>(ai),
            new IAiCliAdapter[] { new ClaudeCliAdapter() },
            Probe(backend)
        );

        var results = await preflight.ProbeAllAsync(CancellationToken.None);

        var claude = Assert.Single(results);
        Assert.True(claude.Available);
        Assert.Contains("9.9.9", claude.Version);
    }

    [Fact]
    public async Task CliPreflight_FallsBackToHostProbe_WhenSandboxProbeDoesNotApply()
    {
        var ai = new AiCliOptions();
        ai.Providers["claude"] = new AiCliProviderOptions
        {
            Executable = "definitely-not-installed-on-host-xyz",
        };
        var preflight = new CliPreflight(
            new StaticOptionsMonitor<AiCliOptions>(ai),
            new IAiCliAdapter[] { new ClaudeCliAdapter() },
            Probe(new FakeBackend(SandboxBackendNames.JobObject))
        );

        var results = await preflight.ProbeAllAsync(CancellationToken.None);

        var claude = Assert.Single(results);
        Assert.False(claude.Available);
        Assert.Contains("không chạy được", claude.Error);
    }
}
