using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Hrm.Infrastructure.Sandbox.Docker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Sandbox;

public sealed class FakeDockerCli : IDockerCli
{
    private readonly Func<string[], DockerCliResult>? _handler;

    public FakeDockerCli(Func<string[], DockerCliResult>? handler = null) => _handler = handler;

    public string Executable => "docker";

    public List<string[]> Calls { get; } = new();

    public Task<DockerCliResult> RunAsync(
        IReadOnlyList<string> args,
        CancellationToken ct,
        TimeSpan? timeout = null
    )
    {
        var call = args.ToArray();
        lock (Calls)
        {
            Calls.Add(call);
        }

        return Task.FromResult(
            _handler?.Invoke(call) ?? new DockerCliResult(0, string.Empty, string.Empty)
        );
    }

    public bool Called(params string[] prefix) =>
        Calls.Any(c => c.Length >= prefix.Length && c.Take(prefix.Length).SequenceEqual(prefix));
}

public sealed class FakeProcessRunner : IHostProcessRunner
{
    private readonly Func<
        HostProcessSpec,
        HostProcessHooks,
        CancellationToken,
        Task<SandboxRunResult>
    > _behaviour;

    public FakeProcessRunner(
        Func<
            HostProcessSpec,
            HostProcessHooks,
            CancellationToken,
            Task<SandboxRunResult>
        >? behaviour = null
    ) =>
        _behaviour =
            behaviour
            ?? (
                (_, _, _) =>
                    Task.FromResult(
                        new SandboxRunResult(
                            0,
                            "ok",
                            string.Empty,
                            false,
                            TimeSpan.FromSeconds(1),
                            false
                        )
                    )
            );

    public HostProcessSpec? Spec { get; private set; }

    public HostProcessHooks? Hooks { get; private set; }

    public Task<SandboxRunResult> RunAsync(
        HostProcessSpec spec,
        HostProcessHooks hooks,
        ILogger logger,
        CancellationToken ct
    )
    {
        Spec = spec;
        Hooks = hooks;
        return _behaviour(spec, hooks, ct);
    }
}

public sealed class FakeEgress : IDockerEgress
{
    public bool Started { get; private set; }

    public bool Disposed { get; private set; }

    public IReadOnlyList<string>? Domains { get; private set; }

    public List<BlockedConnection> Blocked { get; } = new();

    public Task<DockerEgressSession> StartAsync(
        string runId,
        IReadOnlyList<string> allowedDomains,
        long deadlineUnix,
        CancellationToken ct
    )
    {
        Started = true;
        Domains = allowedDomains;
        return Task.FromResult(
            new DockerEgressSession(
                "hrm-sbx-net-" + runId,
                "http://hrm-sbx-proxy-" + runId + ":3128",
                _ => Task.FromResult<IReadOnlyList<BlockedConnection>>(Blocked.ToList()),
                () =>
                {
                    Disposed = true;
                    return ValueTask.CompletedTask;
                }
            )
        );
    }
}

public class DockerRunArgsBuilderTests
{
    private static DockerRunSpec Spec(
        Action<SandboxPolicy>? _ = null,
        SandboxWorkspace? workspace = null,
        string network = "none",
        string? proxy = null,
        string user = "10001:10001",
        IReadOnlyList<SandboxMount>? mounts = null,
        IReadOnlyList<string>? secretNames = null,
        string executable = "claude",
        bool backstop = true
    )
    {
        var policy = new SandboxPolicy(
            "standard",
            2,
            4096,
            600,
            512,
            2048,
            network == "none"
                ? SandboxNetworkPolicy.None
                : SandboxNetworkPolicy.Allowlist(new[] { "api.anthropic.com" }),
            mounts ?? Array.Empty<SandboxMount>(),
            Array.Empty<SandboxEnvVar>()
        );
        return new DockerRunSpec(
            "hrm-sbx-abc",
            "hrm/ai-cli-runner:latest",
            "abc",
            user,
            workspace ?? new SandboxWorkspace("/srv/ws/run1"),
            policy,
            new SandboxCommand(executable, new[] { "-p", "--model", "m" }, "prompt", 1000),
            network,
            proxy,
            1_900_000_000,
            "host:1",
            secretNames ?? Array.Empty<string>(),
            new Dictionary<string, string> { ["CI"] = "1" },
            backstop,
            30,
            "Bot",
            "bot@example.invalid"
        );
    }

    private static string Joined(List<string> args) => string.Join(' ', args);

    [Fact]
    public void Build_AppliesTheHardeningFlags()
    {
        var args = DockerRunArgsBuilder.Build(Spec());
        var text = Joined(args);

        Assert.Equal("run", args[0]);
        Assert.Contains("--read-only", args);
        Assert.Contains("--cap-drop ALL", text);
        Assert.Contains("--security-opt no-new-privileges:true", text);
        Assert.Contains("--user 10001:10001", text);
        Assert.Contains("--network none", text);
        Assert.Contains("--pull never", text);
        Assert.Contains("--init", args);
        Assert.Contains("--memory 4096m", text);
        Assert.Contains("--memory-swap 4096m", text);
        Assert.Contains("--cpus 2", text);
        Assert.Contains("--pids-limit 512", text);
        Assert.Contains("--tmpfs /tmp:rw,exec,nosuid,nodev,size=2048m", text);
        Assert.DoesNotContain("--privileged", text);
        Assert.DoesNotContain("--cap-add", text);
        Assert.DoesNotContain("--pid host", text);
        Assert.DoesNotContain("--network host", text);
        Assert.DoesNotContain("docker.sock", text);
    }

    [Fact]
    public void Build_MountsOnlyTheWorkspace_ReadWrite()
    {
        var args = DockerRunArgsBuilder.Build(Spec());

        var mounts = args.Where((a, i) => i > 0 && args[i - 1] == "--mount").ToList();
        var mount = Assert.Single(mounts);
        Assert.Equal("type=bind,source=/srv/ws/run1,target=/workspace", mount);
        Assert.DoesNotContain(args, a => a == "-v" || a == "--volume");
    }

    [Fact]
    public void Build_GitWorktree_MountsCommonDirWithHooksAndConfigReadOnly_AndSetsGitDir()
    {
        var workspace = new SandboxWorkspace("/srv/ws/run1", "/srv/repos/abc/.git", "run1");

        var args = DockerRunArgsBuilder.Build(Spec(workspace: workspace));

        var mounts = args.Where((a, i) => i > 0 && args[i - 1] == "--mount").ToList();
        Assert.Contains("type=bind,source=/srv/repos/abc/.git,target=/repo-git", mounts);
        Assert.Contains(mounts, m => m.EndsWith("target=/repo-git/hooks,readonly"));
        Assert.Contains(mounts, m => m.EndsWith("target=/repo-git/config,readonly"));
        var env = args.Where((a, i) => i > 0 && args[i - 1] == "-e").ToList();
        Assert.Contains("GIT_DIR=/repo-git/worktrees/run1", env);
        Assert.Contains("GIT_WORK_TREE=/workspace", env);
        Assert.Contains("GIT_CONFIG_KEY_0=safe.directory", env);
    }

    [Fact]
    public void Build_SecretsAreNeverOnTheCommandLine()
    {
        var args = DockerRunArgsBuilder.Build(Spec(secretNames: new[] { "ANTHROPIC_API_KEY" }));

        var env = args.Where((a, i) => i > 0 && args[i - 1] == "-e").ToList();
        Assert.Contains("ANTHROPIC_API_KEY", env);
        Assert.DoesNotContain(env, e => e.StartsWith("ANTHROPIC_API_KEY="));
    }

    [Fact]
    public void Build_ProxyUrlSetsProxyVariables_ForAllowlistNetwork()
    {
        var args = DockerRunArgsBuilder.Build(
            Spec(network: "hrm-sbx-net-abc", proxy: "http://hrm-sbx-proxy-abc:3128")
        );

        var env = args.Where((a, i) => i > 0 && args[i - 1] == "-e").ToList();
        Assert.Contains("HTTPS_PROXY=http://hrm-sbx-proxy-abc:3128", env);
        Assert.Contains("https_proxy=http://hrm-sbx-proxy-abc:3128", env);
        Assert.Contains("--network hrm-sbx-net-abc", Joined(args));
    }

    [Fact]
    public void Build_ReadOnlyMountsAreReadOnly()
    {
        var args = DockerRunArgsBuilder.Build(
            Spec(mounts: new[] { new SandboxMount("/var/cache/nuget", "/nuget") })
        );

        Assert.Contains("type=bind,source=/var/cache/nuget,target=/nuget,readonly", args);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/etc")]
    [InlineData("/srv/../etc")]
    [InlineData("/srv/./data")]
    [InlineData("/srv//../root")]
    public void Build_RejectsBroadOrAmbiguousHostSources(string source)
    {
        Assert.Throws<SandboxPolicyViolationException>(() =>
            DockerRunArgsBuilder.Build(Spec(mounts: new[] { new SandboxMount(source, "/extra") }))
        );
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/workspace")]
    [InlineData("/workspace/cache")]
    [InlineData("/repo-git/config")]
    [InlineData("/tmp")]
    [InlineData("/home/runner")]
    [InlineData("/etc/passwd")]
    [InlineData("/proc")]
    [InlineData("/nuget/../workspace")]
    [InlineData("/nuget/./cache")]
    public void Build_RejectsAdditionalMountOverridingProtectedContainerPaths(string target)
    {
        Assert.Throws<SandboxPolicyViolationException>(() =>
            DockerRunArgsBuilder.Build(
                Spec(mounts: new[] { new SandboxMount("/var/cache/nuget", target) })
            )
        );
    }

    [Fact]
    public void Build_LabelsEveryRunForTheReaper()
    {
        var args = DockerRunArgsBuilder.Build(Spec());

        var labels = args.Where((a, i) => i > 0 && args[i - 1] == "--label").ToList();
        Assert.Contains("hrm.sandbox=1", labels);
        Assert.Contains("hrm.sandbox.kind=run", labels);
        Assert.Contains("hrm.sandbox.run=abc", labels);
        Assert.Contains("hrm.sandbox.deadline=1900000000", labels);
    }

    [Fact]
    public void Build_BackstopWrapsTheCommandInTimeout_AndStripsHostPaths()
    {
        var args = DockerRunArgsBuilder.Build(
            Spec(executable: @"C:\Users\x\AppData\Roaming\npm\claude.cmd")
        );

        var imageIndex = args.IndexOf("hrm/ai-cli-runner:latest");
        Assert.Equal(
            new[] { "timeout", "--kill-after=5", "630", "claude", "-p", "--model", "m" },
            args.Skip(imageIndex + 1)
        );

        var without = DockerRunArgsBuilder.Build(Spec(backstop: false));
        Assert.Equal("claude", without[without.IndexOf("hrm/ai-cli-runner:latest") + 1]);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0:0")]
    [InlineData("root")]
    [InlineData("1000:0")]
    [InlineData("")]
    public void Build_RejectsRootOrInvalidUser(string user)
    {
        Assert.Throws<SandboxPolicyViolationException>(() =>
            DockerRunArgsBuilder.Build(Spec(user: user))
        );
    }

    [Theory]
    [InlineData("/var/run/docker.sock")]
    [InlineData("/run/docker.sock")]
    [InlineData(@"\\.\pipe\docker_engine")]
    [InlineData("/data/a,b")]
    public void Build_RejectsDangerousMountSources(string source)
    {
        var spec = Spec(mounts: new[] { new SandboxMount(source, "/x") });

        Assert.Throws<SandboxPolicyViolationException>(() => DockerRunArgsBuilder.Build(spec));
    }

    [Theory]
    [InlineData("bad name")]
    [InlineData("-rf")]
    [InlineData("../x")]
    public void Build_RejectsBadContainerNames(string name)
    {
        var spec = Spec() with { ContainerName = name };

        Assert.Throws<SandboxPolicyViolationException>(() => DockerRunArgsBuilder.Build(spec));
    }

    [Theory]
    [InlineData("claude", "claude")]
    [InlineData("/usr/local/bin/codex", "codex")]
    [InlineData(@"C:\tools\gemini.EXE", "gemini")]
    [InlineData("claude.cmd", "claude")]
    public void ContainerExecutable_UsesTheBareToolName(string input, string expected)
    {
        Assert.Equal(expected, DockerRunArgsBuilder.ContainerExecutable(input));
    }

    [Fact]
    public void DockerUser_AutoNeverReturnsRoot()
    {
        var user = DockerUser.Resolve("auto");

        Assert.Matches(@"^[1-9][0-9]*:[1-9][0-9]*$", user);
        Assert.Equal("5:6", DockerUser.Resolve("5:6"));
    }
}

public class DockerSandboxTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "hrm-sbx-docker-" + Guid.NewGuid().ToString("N")
    );
    private readonly ListLogger<DockerSandbox> _logger = new();

    public DockerSandboxTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    private SandboxSpec Spec(
        SandboxNetworkPolicy? network = null,
        IReadOnlyList<SandboxEnvVar>? env = null,
        SandboxWorkspace? workspace = null,
        string runId = "run0001"
    )
    {
        var policy = new SandboxPolicy(
            "standard",
            1,
            1024,
            60,
            128,
            512,
            network ?? SandboxNetworkPolicy.None,
            Array.Empty<SandboxMount>(),
            env ?? Array.Empty<SandboxEnvVar>()
        );
        var dir = Path.Combine(_root, "ws-" + runId);
        Directory.CreateDirectory(dir);
        return new SandboxSpec(
            runId,
            workspace ?? new SandboxWorkspace(dir),
            policy,
            new[] { "APPDATA" }
        );
    }

    private DockerSandbox Create(
        FakeDockerCli docker,
        FakeProcessRunner runner,
        IDockerEgress? egress = null
    ) =>
        new(
            docker,
            new StaticOptionsMonitor<SandboxOptions>(new SandboxOptions()),
            egress,
            _logger,
            processRunner: runner
        );

    private static SandboxCommand Command() => new("claude", new[] { "-p" }, "prompt text", 5000);

    [Fact]
    public async Task Run_BuildsHardenedDockerRun_AndForwardsStdinAndSecretsToTheClientOnly()
    {
        var docker = new FakeDockerCli();
        var runner = new FakeProcessRunner();
        await using var sandbox = Create(docker, runner);
        var spec = Spec(env: new[] { new SandboxEnvVar("ANTHROPIC_API_KEY", "sk-secret-value") });

        await sandbox.PrepareAsync(spec, CancellationToken.None);
        var result = await sandbox.RunAsync(Command(), CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        var host = runner.Spec!;
        Assert.Equal("docker", host.FileName);
        Assert.Equal("prompt text", host.StdinText);
        Assert.Equal(5000, host.MaxOutputBytes);
        Assert.Equal(TimeSpan.FromSeconds(60 + 15), host.Timeout);
        Assert.Equal("sk-secret-value", host.Env["ANTHROPIC_API_KEY"]);
        Assert.DoesNotContain(host.Args, a => a.Contains("sk-secret-value"));
        Assert.Contains("--network", host.Args);
        Assert.Equal("none", host.Args[host.Args.ToList().IndexOf("--network") + 1]);
        Assert.Equal("hrm-sbx-run0001", sandbox.ContainerName);
    }

    [Fact]
    public async Task Run_ReportsOutOfMemory_WhenDockerSaysOomKilled()
    {
        var docker = new FakeDockerCli(call =>
            call[0] == "inspect"
                ? new DockerCliResult(0, "true\n", string.Empty)
                : new DockerCliResult(0, string.Empty, string.Empty)
        );
        var runner = new FakeProcessRunner(
            (_, _, _) =>
                Task.FromResult(
                    new SandboxRunResult(
                        137,
                        string.Empty,
                        string.Empty,
                        false,
                        TimeSpan.FromSeconds(2),
                        false
                    )
                )
        );
        await using var sandbox = Create(docker, runner);

        await sandbox.PrepareAsync(Spec(), CancellationToken.None);
        var result = await sandbox.RunAsync(Command(), CancellationToken.None);

        Assert.True(result.OutOfMemory);
        Assert.Equal(137, result.ExitCode);
    }

    [Fact]
    public async Task Run_DoesNotInspectOnSuccess_OrTimeout()
    {
        var docker = new FakeDockerCli();
        var runner = new FakeProcessRunner(
            (_, _, _) =>
                Task.FromResult(
                    new SandboxRunResult(
                        -1,
                        string.Empty,
                        string.Empty,
                        true,
                        TimeSpan.FromSeconds(2),
                        false
                    )
                )
        );
        await using var sandbox = Create(docker, runner);

        await sandbox.PrepareAsync(Spec(), CancellationToken.None);
        var result = await sandbox.RunAsync(Command(), CancellationToken.None);

        Assert.True(result.TimedOut);
        Assert.False(docker.Called("inspect"));
    }

    [Fact]
    public async Task AbortHook_ForceRemovesTheContainer()
    {
        var docker = new FakeDockerCli();
        var runner = new FakeProcessRunner(
            async (_, hooks, _) =>
            {
                await hooks.OnAbort!();
                return new SandboxRunResult(
                    -1,
                    string.Empty,
                    string.Empty,
                    true,
                    TimeSpan.FromSeconds(1),
                    false
                );
            }
        );
        await using var sandbox = Create(docker, runner);

        await sandbox.PrepareAsync(Spec(), CancellationToken.None);
        await sandbox.RunAsync(Command(), CancellationToken.None);

        Assert.True(docker.Called("rm", "--force", "--volumes", "hrm-sbx-run0001"));
    }

    [Fact]
    public async Task Dispose_AlwaysRemovesTheContainer_AndIsIdempotent()
    {
        var docker = new FakeDockerCli();
        var sandbox = Create(
            docker,
            new FakeProcessRunner((_, _, _) => throw new IOException("client crashed"))
        );
        await sandbox.PrepareAsync(Spec(), CancellationToken.None);

        await Assert.ThrowsAsync<IOException>(() =>
            sandbox.RunAsync(Command(), CancellationToken.None)
        );
        await sandbox.DisposeAsync();
        await sandbox.DisposeAsync();

        Assert.Equal(1, docker.Calls.Count(c => c[0] == "rm"));
    }

    [Fact]
    public async Task Allowlist_WithoutEgressProxy_IsRefusedInsteadOfRunningUnfiltered()
    {
        var docker = new FakeDockerCli();
        await using var sandbox = Create(docker, new FakeProcessRunner(), egress: null);

        var ex = await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            sandbox.PrepareAsync(
                Spec(SandboxNetworkPolicy.Allowlist(new[] { "api.anthropic.com" })),
                CancellationToken.None
            )
        );

        Assert.Contains("allowlist", ex.Message);
    }

    [Fact]
    public async Task Allowlist_UsesEgressNetwork_AndLogsBlockedConnections_ThenTearsDown()
    {
        var docker = new FakeDockerCli();
        var runner = new FakeProcessRunner();
        var egress = new FakeEgress();
        egress.Blocked.Add(new BlockedConnection("evil.example.com", 443, "not-allowlisted"));
        var sandbox = Create(docker, runner, egress);

        await sandbox.PrepareAsync(
            Spec(SandboxNetworkPolicy.Allowlist(new[] { "api.anthropic.com" })),
            CancellationToken.None
        );
        await sandbox.RunAsync(Command(), CancellationToken.None);
        await sandbox.DisposeAsync();

        Assert.True(egress.Started);
        Assert.Equal(new[] { "api.anthropic.com" }, egress.Domains);
        var args = runner.Spec!.Args;
        Assert.Equal("hrm-sbx-net-run0001", args[args.ToList().IndexOf("--network") + 1]);
        Assert.Contains("HTTPS_PROXY=http://hrm-sbx-proxy-run0001:3128", args);
        Assert.True(egress.Disposed);
        Assert.Contains("evil.example.com", _logger.All);
    }

    [Fact]
    public async Task Prepare_RejectsUnsafeRunIdsAndMissingWorkspace()
    {
        await using var sandbox = Create(new FakeDockerCli(), new FakeProcessRunner());

        await Assert.ThrowsAsync<SandboxPolicyViolationException>(() =>
            sandbox.PrepareAsync(
                Spec(runId: "ok") with
                {
                    RunId = "bad id;rm -rf",
                },
                CancellationToken.None
            )
        );

        var missing = new SandboxSpec(
            "run2",
            new SandboxWorkspace(Path.Combine(_root, "nope")),
            Spec().Policy
        );
        await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            sandbox.PrepareAsync(missing, CancellationToken.None)
        );
    }

    [Fact]
    public async Task Prepare_GitWorktree_CreatesHooksDir_AndRequiresConfig()
    {
        var common = Path.Combine(_root, "repo", ".git");
        Directory.CreateDirectory(common);
        await using var sandbox = Create(new FakeDockerCli(), new FakeProcessRunner());
        var workspace = new SandboxWorkspace(Path.Combine(_root, "ws-g"), common, "wt1");
        Directory.CreateDirectory(workspace.WorkDir);

        await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            sandbox.PrepareAsync(Spec(workspace: workspace), CancellationToken.None)
        );

        await File.WriteAllTextAsync(Path.Combine(common, "config"), "[core]\n");
        await sandbox.PrepareAsync(Spec(workspace: workspace), CancellationToken.None);

        Assert.True(Directory.Exists(Path.Combine(common, "hooks")));
    }
}

public class DockerBackendAvailabilityTests
{
    private static DockerSandboxBackend Backend(
        Func<string[], DockerCliResult> handler,
        IDockerEgress? egress = null
    ) =>
        new(
            new FakeDockerCli(handler),
            new StaticOptionsMonitor<SandboxOptions>(new SandboxOptions()),
            NullLoggerFactory.Instance,
            egress
        );

    [Fact]
    public async Task DaemonDown_IsUnavailableWithReason()
    {
        var backend = Backend(_ => new DockerCliResult(
            1,
            string.Empty,
            "Cannot connect to the Docker daemon"
        ));

        var availability = await backend.CheckAvailabilityAsync(CancellationToken.None);

        Assert.False(availability.Available);
        Assert.Contains("Cannot connect", availability.Detail);
    }

    [Fact]
    public async Task WindowsContainerMode_IsUnavailable()
    {
        var backend = Backend(_ => new DockerCliResult(0, "windows|26.1.0\n", string.Empty));

        var availability = await backend.CheckAvailabilityAsync(CancellationToken.None);

        Assert.False(availability.Available);
        Assert.Contains("Linux container", availability.Detail);
    }

    [Fact]
    public async Task MissingImage_IsUnavailable_WithBuildHint()
    {
        var backend = Backend(call =>
            call[0] == "version"
                ? new DockerCliResult(0, "linux|26.1.0\n", string.Empty)
                : new DockerCliResult(1, string.Empty, "No such image")
        );

        var availability = await backend.CheckAvailabilityAsync(CancellationToken.None);

        Assert.False(availability.Available);
        Assert.Contains("docker build", availability.Detail);
        Assert.Contains("docker/ai-cli-runner/Dockerfile", availability.Detail);
    }

    [Fact]
    public async Task Ready_AdvertisesContainerIsolation_AndAllowlistOnlyWithEgress()
    {
        DockerCliResult Ok(string[] call) =>
            call[0] == "version"
                ? new DockerCliResult(0, "linux|26.1.0\n", string.Empty)
                : new DockerCliResult(0, "sha256:abc\n", string.Empty);

        var withoutEgress = await Backend(Ok).CheckAvailabilityAsync(CancellationToken.None);
        var withEgress = await Backend(Ok, new FakeEgress())
            .CheckAvailabilityAsync(CancellationToken.None);

        Assert.True(withoutEgress.Available);
        Assert.True(withoutEgress.Capabilities.HasFlag(SandboxCapabilities.FilesystemIsolation));
        Assert.True(withoutEgress.Capabilities.HasFlag(SandboxCapabilities.MemoryLimit));
        Assert.False(withoutEgress.Capabilities.HasFlag(SandboxCapabilities.NetworkAllowlist));
        Assert.True(withEgress.Capabilities.HasFlag(SandboxCapabilities.NetworkAllowlist));
    }
}
