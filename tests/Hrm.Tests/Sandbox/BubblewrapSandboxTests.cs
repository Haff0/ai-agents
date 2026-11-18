using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Hrm.Infrastructure.Sandbox.Bubblewrap;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Sandbox;

public sealed class FakeHostPaths : IHostPaths
{
    private readonly HashSet<string> _existing;
    private readonly Dictionary<string, string> _links;
    private readonly Dictionary<string, string> _final;

    public FakeHostPaths(
        IEnumerable<string> existing,
        Dictionary<string, string>? links = null,
        Dictionary<string, string>? final = null
    )
    {
        _existing = existing.ToHashSet(StringComparer.Ordinal);
        _links = links ?? new Dictionary<string, string>();
        _final = final ?? new Dictionary<string, string>();
        foreach (var link in _links.Keys)
        {
            _existing.Add(link);
        }
    }

    public bool Exists(string path) => _existing.Contains(path);

    public string? LinkTarget(string path) =>
        _links.TryGetValue(path, out var target) ? target : null;

    public string? ResolveFinal(string path) =>
        _final.TryGetValue(path, out var real) ? real : null;
}

public class BubblewrapArgsBuilderTests
{
    private static BubblewrapRunSpec Spec(
        SandboxNetworkPolicy? network = null,
        SandboxWorkspace? workspace = null,
        string? exeDir = null,
        IReadOnlyList<string>? extra = null,
        IReadOnlyList<SandboxMount>? mounts = null
    ) =>
        new(
            workspace ?? new SandboxWorkspace("/srv/ws/run1"),
            new SandboxPolicy(
                "standard",
                2,
                2048,
                300,
                256,
                1024,
                network ?? SandboxNetworkPolicy.None,
                mounts ?? Array.Empty<SandboxMount>(),
                Array.Empty<SandboxEnvVar>()
            ),
            new SandboxCommand("claude", new[] { "-p", "--model", "m" }, "prompt", 1000),
            extra ?? Array.Empty<string>(),
            exeDir,
            UseSystemdScope: false
        );

    private static readonly FakeHostPaths TypicalHost = new(
        new[] { "/usr", "/etc/ssl", "/etc/hosts", "/etc/nsswitch.conf", "/srv/ws/run1" },
        new Dictionary<string, string>
        {
            ["/bin"] = "usr/bin",
            ["/lib"] = "usr/lib",
            ["/lib64"] = "usr/lib64",
            ["/etc/resolv.conf"] = "../run/systemd/resolve/stub-resolv.conf",
        },
        new Dictionary<string, string>
        {
            ["/etc/resolv.conf"] = "/run/systemd/resolve/stub-resolv.conf",
        }
    );

    [Fact]
    public void Build_UnsharesNamespaces_AndDiesWithParent()
    {
        var args = BubblewrapArgsBuilder.BuildBwrapArgs(Spec(), TypicalHost);

        foreach (
            var flag in new[]
            {
                "--die-with-parent",
                "--new-session",
                "--unshare-user",
                "--unshare-pid",
                "--unshare-ipc",
                "--unshare-uts",
            }
        )
        {
            Assert.Contains(flag, args);
        }

        Assert.Contains("--unshare-net", args);
    }

    [Fact]
    public void Build_NetworkAllowlist_SharesHostNetwork_BecauseDomainsCannotBeFilteredHere()
    {
        var args = BubblewrapArgsBuilder.BuildBwrapArgs(
            Spec(network: SandboxNetworkPolicy.Allowlist(new[] { "api.anthropic.com" })),
            TypicalHost
        );

        Assert.DoesNotContain("--unshare-net", args);
    }

    [Fact]
    public void Build_ExposesOnlySystemPathsReadOnly_AndTheWorkspaceWritable()
    {
        var args = BubblewrapArgsBuilder.BuildBwrapArgs(Spec(), TypicalHost);
        var text = string.Join(' ', args);

        Assert.Contains("--ro-bind /usr /usr", text);
        Assert.Contains("--ro-bind /etc/ssl /etc/ssl", text);
        Assert.Contains("--bind /srv/ws/run1 /srv/ws/run1", text);
        Assert.Contains("--chdir /srv/ws/run1", text);
        Assert.Contains("--tmpfs /tmp", text);
        // Không bao giờ phơi home/root/toàn bộ /
        Assert.DoesNotContain("--ro-bind / /", text);
        Assert.DoesNotContain("--bind / /", text);
        Assert.DoesNotContain("/home", text.Replace("/tmp/home", string.Empty));
        Assert.DoesNotContain("--dev-bind", text);
    }

    [Fact]
    public void Build_SymlinkedSystemDirsStaySymlinks_AndResolvConfIsBoundFromItsRealTarget()
    {
        var args = BubblewrapArgsBuilder.BuildBwrapArgs(Spec(), TypicalHost);
        var text = string.Join(' ', args);

        Assert.Contains("--symlink usr/bin /bin", text);
        Assert.Contains("--symlink usr/lib64 /lib64", text);
        Assert.Contains("--ro-bind /run/systemd/resolve/stub-resolv.conf /etc/resolv.conf", text);
    }

    [Fact]
    public void Build_GitWorktree_BindsCommonDirWithHooksAndConfigReadOnly()
    {
        var host = new FakeHostPaths(
            new[] { "/usr", "/srv/repos/abc/.git/hooks", "/srv/repos/abc/.git/config" }
        );
        var workspace = new SandboxWorkspace("/srv/ws/run1", "/srv/repos/abc/.git", "run1");

        var text = string.Join(
            ' ',
            BubblewrapArgsBuilder.BuildBwrapArgs(Spec(workspace: workspace), host)
        );

        Assert.Contains("--bind /srv/repos/abc/.git /srv/repos/abc/.git", text);
        Assert.Contains("--ro-bind /srv/repos/abc/.git/hooks /srv/repos/abc/.git/hooks", text);
        Assert.Contains("--ro-bind /srv/repos/abc/.git/config /srv/repos/abc/.git/config", text);
    }

    [Fact]
    public void Build_HooksAndConfigBindsComeAfterTheWritableCommonDir()
    {
        var host = new FakeHostPaths(
            new[] { "/usr", "/srv/repos/abc/.git/hooks", "/srv/repos/abc/.git/config" }
        );
        var workspace = new SandboxWorkspace("/srv/ws/run1", "/srv/repos/abc/.git", "run1");

        var text = string.Join(
            ' ',
            BubblewrapArgsBuilder.BuildBwrapArgs(Spec(workspace: workspace), host)
        );

        // bind chồng phải đứng sau bind cha, nếu không bind ghi được sẽ che mất bind chỉ-đọc.
        var common = text.IndexOf(
            "--bind /srv/repos/abc/.git /srv/repos/abc/.git",
            StringComparison.Ordinal
        );
        var hooks = text.IndexOf("--ro-bind /srv/repos/abc/.git/hooks", StringComparison.Ordinal);
        var config = text.IndexOf("--ro-bind /srv/repos/abc/.git/config", StringComparison.Ordinal);
        Assert.True(common >= 0);
        Assert.True(hooks > common);
        Assert.True(config > common);
    }

    [Fact]
    public void Build_ExtraReadOnlyAndPolicyMounts_AndExecutableDirectory_AreReadOnly()
    {
        var host = new FakeHostPaths(
            new[] { "/usr", "/opt/node", "/var/cache/nuget", "/home/u/.nvm/v20" }
        );

        var args = BubblewrapArgsBuilder.BuildBwrapArgs(
            Spec(
                exeDir: "/home/u/.nvm/v20",
                extra: new[] { "/opt/node" },
                mounts: new[] { new SandboxMount("/var/cache/nuget", "/nuget") }
            ),
            host
        );
        var text = string.Join(' ', args);

        Assert.Contains("--ro-bind /opt/node /opt/node", text);
        Assert.Contains("--ro-bind /var/cache/nuget /var/cache/nuget", text);
        Assert.Contains("--ro-bind /home/u/.nvm/v20 /home/u/.nvm/v20", text);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/srv")]
    [InlineData("/srv/ws")]
    [InlineData("/srv/ws/run1")]
    [InlineData("/srv/ws/run1/private")]
    [InlineData("/srv/repos/abc/.git")]
    [InlineData("/srv/repos/abc")]
    public void Build_RejectsReadOnlyMountsExposingOrOverridingWorktree(string path)
    {
        var spec = Spec(
            workspace: new SandboxWorkspace("/srv/ws/run1", "/srv/repos/abc/.git", "run1"),
            extra: new[] { path }
        );

        Assert.Throws<SandboxPolicyViolationException>(() =>
            BubblewrapArgsBuilder.BuildBwrapArgs(spec, new FakeHostPaths(new[] { path, "/usr" }))
        );
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/srv/ws/../secrets")]
    [InlineData("/srv//ws")]
    [InlineData("/srv/ws/./run1")]
    public void Build_RejectsRootOrNonCanonicalWorkDir(string path)
    {
        Assert.Throws<SandboxPolicyViolationException>(() =>
            BubblewrapArgsBuilder.BuildBwrapArgs(
                Spec(workspace: new SandboxWorkspace(path)),
                TypicalHost
            )
        );
    }

    [Theory]
    [InlineData("/srv/../private")]
    [InlineData("/srv//private")]
    [InlineData("/")]
    public void Build_RejectsNonCanonicalExtraReadOnlyPaths(string path)
    {
        Assert.Throws<SandboxPolicyViolationException>(() =>
            BubblewrapArgsBuilder.BuildBwrapArgs(Spec(extra: new[] { path }), TypicalHost)
        );
    }

    [Fact]
    public void Build_CommandComesLast_AfterDoubleDash_WithArgsUntouched()
    {
        var args = BubblewrapArgsBuilder.BuildBwrapArgs(Spec(), TypicalHost);

        var separator = args.LastIndexOf("--");
        Assert.Equal(new[] { "claude", "-p", "--model", "m" }, args.Skip(separator + 1));
    }

    [Theory]
    [InlineData("relative/path")]
    [InlineData("C:/windows/path")]
    [InlineData("")]
    public void Build_RejectsNonAbsoluteWorkspace(string workDir)
    {
        var spec = Spec(workspace: new SandboxWorkspace(workDir));

        Assert.Throws<SandboxPolicyViolationException>(() =>
            BubblewrapArgsBuilder.BuildBwrapArgs(spec, TypicalHost)
        );
    }

    [Fact]
    public void Build_RemovesSystemdBusVariablesFromTheSandboxEnvironment()
    {
        var args = BubblewrapArgsBuilder.BuildBwrapArgs(Spec(), TypicalHost);
        var text = string.Join(' ', args);

        Assert.Contains("--unsetenv XDG_RUNTIME_DIR", text);
        Assert.Contains("--unsetenv DBUS_SESSION_BUS_ADDRESS", text);
        // phải đứng trước lệnh (sau "--" mọi thứ là argv của CLI)
        Assert.True(
            text.IndexOf("--unsetenv", StringComparison.Ordinal)
                < text.IndexOf(" -- ", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/bin")]
    [InlineData("/opt")]
    [InlineData("/usr/local")]
    [InlineData("/usr/local/lib/node_modules/claude")]
    [InlineData("/etc/x")]
    [InlineData("/tmp/tools")]
    [InlineData("relative/dir")]
    [InlineData("")]
    public void ExposableExecutableDirectory_RejectsRootSystemAndShallowDirectories(
        string directory
    )
    {
        Assert.Null(BubblewrapArgsBuilder.ExposableExecutableDirectory(directory));
    }

    [Theory]
    [InlineData("/home/u/.nvm/versions/node/v20", "/home/u/.nvm/versions/node/v20")]
    [InlineData("/opt/claude/", "/opt/claude")]
    public void ExposableExecutableDirectory_AllowsDedicatedInstallPrefixes(
        string directory,
        string expected
    )
    {
        Assert.Equal(expected, BubblewrapArgsBuilder.ExposableExecutableDirectory(directory));
    }

    [Fact]
    public void Build_NeverBindsTheWholeHost_EvenWhenTheResolvedExecutableDirectoryIsRoot()
    {
        // Regression: /bin/sh ⇒ heuristic ".../bin ⇒ cha" cho "/" và `--ro-bind / /` phơi toàn bộ filesystem host.
        var args = BubblewrapArgsBuilder.BuildBwrapArgs(
            Spec(exeDir: "/"),
            new FakeHostPaths(new[] { "/usr", "/" })
        );
        var text = string.Join(' ', args);

        Assert.DoesNotContain("--ro-bind / /", text);
        Assert.DoesNotContain("--bind / /", text);
    }

    [Fact]
    public void ParseCgroupLimits_ReportsOnlyLimitsTheCgroupReallyHas()
    {
        var policy = new SandboxPolicy(
            "probe",
            0.5,
            64,
            10,
            16,
            16,
            SandboxNetworkPolicy.None,
            Array.Empty<SandboxMount>(),
            Array.Empty<SandboxEnvVar>()
        );

        var all = BubblewrapSandboxBackend.ParseCgroupLimits(
            "pids=16\nmem=67108864\ncpu=50000 100000\n",
            policy
        );
        var pidsOnly = BubblewrapSandboxBackend.ParseCgroupLimits(
            "pids=16\nmem=max\ncpu=\n",
            policy
        );
        var none = BubblewrapSandboxBackend.ParseCgroupLimits("pids=\nmem=\ncpu=\n", policy);
        var wrong = BubblewrapSandboxBackend.ParseCgroupLimits(
            "pids=max\nmem=max\ncpu=max 100000\n",
            policy
        );

        Assert.Equal(
            SandboxCapabilities.ProcessLimit
                | SandboxCapabilities.MemoryLimit
                | SandboxCapabilities.CpuLimit,
            all
        );
        Assert.Equal(SandboxCapabilities.ProcessLimit, pidsOnly);
        Assert.Equal(SandboxCapabilities.None, none);
        Assert.Equal(SandboxCapabilities.None, wrong);
    }

    [Fact]
    public void SystemdBusEnvironment_ForwardsOnlyTheTwoBusVariables_WhenSet()
    {
        var oldRuntime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var oldBus = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", "/run/user/1234");
        Environment.SetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS", null);
        try
        {
            var env = BubblewrapArgsBuilder.SystemdBusEnvironment();

            Assert.Equal("/run/user/1234", env["XDG_RUNTIME_DIR"]);
            Assert.False(env.ContainsKey("DBUS_SESSION_BUS_ADDRESS"));
            Assert.Equal(2, BubblewrapArgsBuilder.SystemdBusVariables.Length);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", oldRuntime);
            Environment.SetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS", oldBus);
        }
    }

    [Fact]
    public void SystemdScope_EnforcesMemoryTasksAndCpuFromThePolicy()
    {
        var policy = new SandboxPolicy(
            "standard",
            1.5,
            2048,
            300,
            256,
            1024,
            SandboxNetworkPolicy.None,
            Array.Empty<SandboxMount>(),
            Array.Empty<SandboxEnvVar>()
        );

        var args = BubblewrapArgsBuilder.BuildSystemdScopeArgs(policy);

        Assert.Contains("MemoryMax=2048M", args);
        Assert.Contains("MemorySwapMax=0", args);
        Assert.Contains("TasksMax=256", args);
        Assert.Contains("CPUQuota=150%", args);
        Assert.Equal("--", args[^1]);
        Assert.Contains("--scope", args);
    }

    [Fact]
    public void SandboxEnvironment_UsesPrivateHome_AndGitIdentity()
    {
        var env = BubblewrapArgsBuilder.SandboxEnvironment(
            new SandboxOptions { GitUserName = "Bot", GitUserEmail = "b@x.invalid" }
        );

        Assert.Equal("/tmp/home", env["HOME"]);
        Assert.Equal("Bot", env["GIT_AUTHOR_NAME"]);
        Assert.Equal("safe.directory", env["GIT_CONFIG_KEY_0"]);
    }

    [Fact]
    public async Task Backend_IsUnavailableOffLinux_WithReason()
    {
        if (OperatingSystem.IsLinux())
        {
            return; // trên Linux phụ thuộc vào máy; phần thật nằm ở test tích hợp
        }

        var backend = new BubblewrapSandboxBackend(
            new StaticOptionsMonitor<SandboxOptions>(new SandboxOptions()),
            NullLoggerFactory.Instance
        );

        var availability = await backend.CheckAvailabilityAsync(CancellationToken.None);

        Assert.False(availability.Available);
        Assert.Contains("Linux", availability.Detail);
        Assert.Contains("Allowlist", backend.Limitations);
    }
}

/// <summary>Cần Linux có bubblewrap dùng được; tự Skip nơi khác (Windows, CI không có user namespace).</summary>
[Collection("BubblewrapSandbox")]
public class BubblewrapIntegrationTests
{
    private static RealRunnerHarness Harness(
        Action<SandboxOptions>? configure = null,
        params string[] whitelist
    ) =>
        new(
            options => new BubblewrapSandboxBackend(options, NullLoggerFactory.Instance),
            configure,
            "Production",
            false,
            whitelist
        );

    private static async Task<RealRunnerHarness> ReadyAsync(
        Action<SandboxOptions>? configure = null,
        params string[] whitelist
    )
    {
        var h = Harness(configure, whitelist);
        // Backend chỉ biết có dùng systemd scope hay không sau khi kiểm tra khả dụng.
        var availability = await h.Backend.CheckAvailabilityAsync(CancellationToken.None);
        Assert.True(availability.Available, availability.Detail);
        return h;
    }

    [BubblewrapFact]
    public async Task FilesOutsideTheWorkspace_AreInvisible()
    {
        using var h = await ReadyAsync();
        var outside = Path.Combine(h.Root, "outside");
        Directory.CreateDirectory(outside);
        var canary = Path.Combine(outside, "canary.txt");
        await File.WriteAllTextAsync(canary, "CANARY-OUTSIDE-WORKSPACE");

        var result = await h.Runner.RunAsync(
            h.Script(string.Empty, $"cat '{canary}' 2>&1; ls '{outside}' 2>&1; echo finished"),
            CancellationToken.None
        );

        Assert.DoesNotContain("CANARY-OUTSIDE-WORKSPACE", result.Stdout);
        Assert.Contains("No such file or directory", result.Stdout);
        Assert.Contains("finished", result.Stdout);
    }

    [BubblewrapFact]
    public async Task WorkspaceIsWritable_ButSystemPathsAreReadOnly()
    {
        using var h = await ReadyAsync();

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                "echo hi > ok.txt; echo ws=$?; touch /usr/evil 2>/dev/null; echo usr=$?"
            ),
            CancellationToken.None
        );

        Assert.Contains("ws=0", result.Stdout);
        Assert.DoesNotContain("usr=0", result.Stdout);
        Assert.True(File.Exists(Path.Combine(h.WorkDir, "ok.txt")));
    }

    [BubblewrapFact]
    public async Task WorkerEnvironment_IsInvisible()
    {
        Environment.SetEnvironmentVariable("HRM_SBX_BW_SECRET", "worker-secret-1234");
        try
        {
            using var h = await ReadyAsync();

            var result = await h.Runner.RunAsync(
                h.Script(string.Empty, "env"),
                CancellationToken.None
            );

            Assert.DoesNotContain("HRM_SBX_BW_SECRET", result.Stdout);
            Assert.DoesNotContain("worker-secret-1234", result.Stdout);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_SBX_BW_SECRET", null);
        }
    }

    [BubblewrapFact]
    public async Task NetworkNone_HasNoRouteOut()
    {
        using var h = await ReadyAsync();

        var result = await h.Runner.RunAsync(
            h.Script(
                string.Empty,
                "bash -c 'exec 3<>/dev/tcp/1.1.1.1/443' 2>/dev/null && echo CONNECTED || echo BLOCKED"
            ),
            CancellationToken.None
        );

        Assert.Contains("BLOCKED", result.Stdout);
    }

    [BubblewrapFact]
    public async Task Timeout_KillsTheWholeTree()
    {
        using var h = await ReadyAsync();

        var result = await h.Runner.RunAsync(
            h.Script(string.Empty, "sleep 120 & sleep 120", TimeSpan.FromSeconds(3)),
            CancellationToken.None
        );

        Assert.True(result.TimedOut);
    }

    [BubblewrapFact]
    public async Task ProcessLimit_AppliesWhenSystemdScopeIsAvailable()
    {
        using var h = await ReadyAsync(o =>
        {
            foreach (var limits in o.TierLimits.Values)
            {
                limits.MaxProcesses = 20;
            }
        });
        var availability = await h.Backend.CheckAvailabilityAsync(CancellationToken.None);
        if (!availability.Capabilities.HasFlag(SandboxCapabilities.ProcessLimit))
        {
            return; // không có cgroup v2 cho user: backend đã công bố không cưỡng chế được giới hạn này
        }

        var result = await h.Runner.RunAsync(
            h.Script(string.Empty, ShellSnippets.ForkStormThenCountPids(100)),
            CancellationToken.None
        );

        ShellSnippets.AssertForkStormContained(result.Stdout, result.ExitCode, result.TimedOut, 40);
    }
}
