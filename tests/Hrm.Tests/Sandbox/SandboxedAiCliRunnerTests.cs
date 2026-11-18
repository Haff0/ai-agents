using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Sandbox;

public class SandboxedAiCliRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "hrm-sbx-runner-" + Guid.NewGuid().ToString("N")
    );
    private readonly ListLogger<SandboxedAiCliRunner> _logger = new();

    public SandboxedAiCliRunnerTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    private string MakeRunDir(string name = "run1")
    {
        var dir = Path.Combine(_root, "workspaces", "runs", name);
        Directory.CreateDirectory(dir);
        // Dưới gốc workspace chỉ git worktree mới được mount (file .git như worktree thật).
        File.WriteAllText(Path.Combine(dir, ".git"), string.Empty);
        return dir;
    }

    private SandboxedAiCliRunner CreateRunner(
        FakeBackend backend,
        string environment = "Development",
        Action<SandboxOptions>? configure = null,
        Action<AiCliOptions>? configureCli = null
    )
    {
        var aiOptions = new AiCliOptions();
        aiOptions.Providers["claude"] = new AiCliProviderOptions
        {
            DefaultModel = "m",
            EnvWhitelist = { "HRM_SBX_TEST_API_KEY", "APPDATA", "HRM_SBX_TEST_MISSING" },
        };
        configureCli?.Invoke(aiOptions);

        var sandboxOptions = new SandboxOptions
        {
            ScratchRoot = Path.Combine(_root, "scratch"),
            Backend = backend.Name,
        };
        configure?.Invoke(sandboxOptions);

        var workspace = new WorkspaceOptions { RootPath = Path.Combine(_root, "workspaces") };
        var selector = SandboxTestHelpers.Selector(sandboxOptions, environment, backend);
        return new SandboxedAiCliRunner(
            new StaticOptionsMonitor<AiCliOptions>(aiOptions),
            new StaticOptionsMonitor<SandboxOptions>(sandboxOptions),
            Options.Create(workspace),
            new IAiCliAdapter[] { new ClaudeCliAdapter() },
            selector,
            _logger
        );
    }

    private static FakeBackend Backend(
        Func<FakeSandbox>? factory = null,
        bool unsandboxed = false
    ) =>
        new(
            unsandboxed ? SandboxBackendNames.None : SandboxBackendNames.Docker,
            unsandboxed: unsandboxed,
            capabilities: SandboxCapabilities.FilesystemIsolation
                | SandboxCapabilities.NetworkAllowlist,
            factory: factory
        );

    private AiCliRequest Request(
        string workDir,
        SandboxHint? hint = null,
        IReadOnlyDictionary<string, string>? env = null
    ) =>
        new(
            "claude",
            string.Empty,
            "SECRET PROMPT TEXT",
            workDir,
            TimeSpan.FromMinutes(7),
            Env: env,
            ExecutionHints: hint
        );

    [Fact]
    public async Task NoTools_UsesEmptyTempChildAndOnlyCliCredentials()
    {
        string[] names = ["RocketChat__ContentKey", "HAFF_TEST_PAT", "ConnectionStrings__Main"];
        var prior = names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        var workDir = Path.Combine(_root, "chat-empty");
        Directory.CreateDirectory(workDir);
        try
        {
            foreach (var name in names)
                Environment.SetEnvironmentVariable(name, "synthetic-secret");
            var backend = new FakeBackend(
                "Docker",
                capabilities: SandboxCapabilities.FilesystemIsolation
                    | SandboxCapabilities.EnvironmentIsolation
            );
            var runner = CreateRunner(
                backend,
                configureCli: o => o.Providers["claude"].EnvWhitelist.AddRange(names)
            );
            await runner.RunAsync(
                Request(workDir, env: names.ToDictionary(n => n, _ => "synthetic-secret")) with
                {
                    ToolPolicy = AiCliToolPolicy.NoTools,
                },
                default
            );
            var spec = Assert.Single(backend.Created).Spec!;
            Assert.Equal(workDir, spec.Workspace.WorkDir);
            Assert.Null(spec.Workspace.GitCommonDir);
            Assert.Empty(Directory.EnumerateFileSystemEntries(workDir));
            foreach (var name in names)
                Assert.DoesNotContain(name, spec.Policy.EnvNames);
            Assert.Empty(spec.HostPassThroughEnv!);
            Assert.DoesNotContain("synthetic-secret", _logger.All);
        }
        finally
        {
            foreach (var name in names)
                Environment.SetEnvironmentVariable(name, prior[name]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoTools_RejectsUnsandboxedOrIncompleteIsolationBeforeInvocation(
        bool unsandboxed
    )
    {
        var backend = Backend(unsandboxed: unsandboxed);
        var runner = CreateRunner(backend);
        await Assert.ThrowsAsync<SandboxPolicyViolationException>(() =>
            runner.RunAsync(
                Request(MakeRunDir()) with
                {
                    ToolPolicy = AiCliToolPolicy.NoTools,
                },
                default
            )
        );
        Assert.Empty(backend.Created);
    }

    [Fact]
    public async Task RunsInsideTheSandbox_AndMapsTheResult()
    {
        var backend = Backend(() =>
            new FakeSandbox(
                "Docker",
                (_, _, _) =>
                    Task.FromResult(
                        new SandboxRunResult(3, "out", "err", false, TimeSpan.FromSeconds(2), true)
                    )
            )
        );
        var runner = CreateRunner(backend);
        var runDir = MakeRunDir();

        var result = await runner.RunAsync(Request(runDir), CancellationToken.None);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("out", result.Stdout);
        Assert.Equal("err", result.Stderr);
        Assert.True(result.Truncated);
        Assert.False(result.TimedOut);
        var sandbox = Assert.Single(backend.Created);
        Assert.True(sandbox.Disposed);
        Assert.Equal(runDir, sandbox.Spec!.Workspace.WorkDir);
        Assert.Equal("claude", sandbox.Command!.Executable);
        Assert.Equal("SECRET PROMPT TEXT", sandbox.Command.StdinText);
        Assert.Equal(7 * 60, sandbox.Spec.Policy.TimeoutSec);
    }

    [Fact]
    public async Task TimeoutAndLimitNotes_FlowBackToTheCaller()
    {
        var backend = Backend(() =>
            new FakeSandbox(
                "Docker",
                (_, _, _) =>
                    Task.FromResult(
                        new SandboxRunResult(
                            137,
                            string.Empty,
                            "x",
                            false,
                            TimeSpan.FromSeconds(1),
                            false,
                            OutOfMemory: true
                        )
                    )
            )
        );
        var runner = CreateRunner(backend);

        var result = await runner.RunAsync(Request(MakeRunDir()), CancellationToken.None);

        Assert.Contains("giới hạn RAM", result.Stderr);

        var timeoutBackend = Backend(() =>
            new FakeSandbox(
                "Docker",
                (_, _, _) =>
                    Task.FromResult(
                        new SandboxRunResult(
                            -1,
                            string.Empty,
                            string.Empty,
                            true,
                            TimeSpan.FromSeconds(1),
                            false
                        )
                    )
            )
        );
        var timedOut = await CreateRunner(timeoutBackend)
            .RunAsync(Request(MakeRunDir("run2")), CancellationToken.None);
        Assert.True(timedOut.TimedOut);
        Assert.Equal(-1, timedOut.ExitCode);
    }

    [Fact]
    public async Task SandboxIsAlwaysDisposed_OnFailureAndCancellation()
    {
        var failing = Backend(() =>
            new FakeSandbox("Docker", (_, _, _) => throw new IOException("disk gone"))
        );
        await Assert.ThrowsAsync<IOException>(() =>
            CreateRunner(failing).RunAsync(Request(MakeRunDir()), CancellationToken.None)
        );
        Assert.True(Assert.Single(failing.Created).Disposed);

        using var cts = new CancellationTokenSource();
        var cancelling = Backend(() =>
            new FakeSandbox(
                "Docker",
                async (_, _, ct) =>
                {
                    cts.Cancel();
                    await Task.Delay(Timeout.Infinite, ct);
                    return null!;
                }
            )
        );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateRunner(cancelling).RunAsync(Request(MakeRunDir("run2")), cts.Token)
        );
        Assert.True(Assert.Single(cancelling.Created).Disposed);
    }

    [Fact]
    public async Task PrepareFailure_BecomesSandboxUnavailable_AndStillDisposes()
    {
        var backend = Backend(() =>
            new FakeSandbox("Docker") { PrepareFailure = new IOException("no daemon") }
        );

        var ex = await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            CreateRunner(backend).RunAsync(Request(MakeRunDir()), CancellationToken.None)
        );

        Assert.Contains("no daemon", ex.Message);
        Assert.True(Assert.Single(backend.Created).Disposed);
    }

    [Fact]
    public async Task OnlyTheProvidersApiKeyIsForwarded_NotTheWorkersEnvironment()
    {
        Environment.SetEnvironmentVariable("HRM_SBX_TEST_API_KEY", "key-value-12345");
        Environment.SetEnvironmentVariable("HRM_SBX_TEST_WORKER_SECRET", "worker-secret-value");
        try
        {
            var backend = Backend();
            var runner = CreateRunner(backend);

            await runner.RunAsync(
                Request(
                    MakeRunDir(),
                    env: new Dictionary<string, string>
                    {
                        ["REQ_VAR"] = "req",
                        ["PATH"] = "evil",
                        ["bad name"] = "x",
                    }
                ),
                CancellationToken.None
            );

            var spec = backend.Created[0].Spec!;
            var env = spec.Policy.Env.ToDictionary(e => e.Name, e => e.Value);
            Assert.Equal("key-value-12345", env["HRM_SBX_TEST_API_KEY"]);
            Assert.Equal("req", env["REQ_VAR"]);
            Assert.DoesNotContain("HRM_SBX_TEST_WORKER_SECRET", env.Keys);
            Assert.DoesNotContain("HRM_SBX_TEST_MISSING", env.Keys);
            Assert.DoesNotContain("PATH", env.Keys);
            Assert.DoesNotContain("APPDATA", env.Keys);
            Assert.DoesNotContain("bad name", env.Keys);
            // Biến host-local được báo riêng cho backend chạy trên host, không đi vào policy.
            Assert.Contains("APPDATA", spec.HostPassThroughEnv!);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_SBX_TEST_API_KEY", null);
            Environment.SetEnvironmentVariable("HRM_SBX_TEST_WORKER_SECRET", null);
        }
    }

    [Fact]
    public async Task EmptyWhitelistedVariable_IsNotForwarded()
    {
        // compose đặt ANTHROPIC_API_KEY=${ANTHROPIC_API_KEY:-} ⇒ biến rỗng; CLI sẽ coi "đặt nhưng rỗng" là khoá hỏng.
        Environment.SetEnvironmentVariable("HRM_SBX_TEST_API_KEY", string.Empty);
        try
        {
            var backend = Backend();

            await CreateRunner(backend).RunAsync(Request(MakeRunDir()), CancellationToken.None);

            Assert.DoesNotContain("HRM_SBX_TEST_API_KEY", backend.Created[0].Spec!.Policy.EnvNames);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_SBX_TEST_API_KEY", null);
        }
    }

    [Fact]
    public async Task Logs_EnvNamesButNeverValuesOrPrompt()
    {
        Environment.SetEnvironmentVariable("HRM_SBX_TEST_API_KEY", "key-value-12345");
        try
        {
            await CreateRunner(Backend()).RunAsync(Request(MakeRunDir()), CancellationToken.None);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HRM_SBX_TEST_API_KEY", null);
        }

        Assert.Contains("HRM_SBX_TEST_API_KEY", _logger.All);
        Assert.DoesNotContain("key-value-12345", _logger.All);
        Assert.DoesNotContain("SECRET PROMPT TEXT", _logger.All);
    }

    [Fact]
    public async Task HintDrivesTheProfile()
    {
        var backend = Backend();
        var runner = CreateRunner(backend);

        await runner.RunAsync(
            Request(MakeRunDir(), new SandboxHint(ModelTier.T3, SensitiveArea: true)),
            CancellationToken.None
        );

        var policy = backend.Created[0].Spec!.Policy;
        Assert.Equal(SandboxPolicyResolver.StrictProfile, policy.Profile);
        Assert.Equal(new[] { "api.anthropic.com" }, policy.Network.AllowedDomains);
    }

    [Fact]
    public async Task ProjectDenyNetwork_UsesNoNetworkWithCapableBackend()
    {
        var backend = new FakeBackend(
            SandboxBackendNames.Docker,
            capabilities: SandboxCapabilities.FilesystemIsolation
                | SandboxCapabilities.NetworkIsolation
                | SandboxCapabilities.NetworkAllowlist
        );
        await CreateRunner(backend)
            .RunAsync(
                Request(MakeRunDir(), new SandboxHint(AllowNetwork: false)),
                CancellationToken.None
            );

        Assert.Equal(
            SandboxNetworkMode.None,
            Assert.Single(backend.Created).Spec!.Policy.Network.Mode
        );
    }

    [Fact]
    public async Task ProjectDenyNetwork_RejectsBackendWithoutNetworkIsolation()
    {
        var backend = Backend(); // Có allowlist nhưng không cưỡng chế chặn toàn bộ mạng.
        var ex = await Assert.ThrowsAsync<SandboxPolicyViolationException>(() =>
            CreateRunner(backend)
                .RunAsync(
                    Request(MakeRunDir(), new SandboxHint(AllowNetwork: false)),
                    CancellationToken.None
                )
        );

        Assert.Contains("cannot enforce project network isolation", ex.Message);
        Assert.Empty(backend.Created);
    }

    [Fact]
    public async Task TooBroadWorkDir_IsReplacedByAnEmptyScratchDirectory_ThatIsDeleted()
    {
        var backend = Backend();
        var runner = CreateRunner(backend);

        // System temp là tổ tiên của gốc workspace ⇒ không được mount.
        await runner.RunAsync(Request(Path.GetTempPath()), CancellationToken.None);

        var workDir = backend.Created[0].Spec!.Workspace.WorkDir;
        Assert.NotEqual(Path.GetFullPath(Path.GetTempPath()), workDir);
        Assert.StartsWith(Path.Combine(_root, "scratch"), workDir);
        Assert.False(Directory.Exists(workDir));
    }

    [Theory]
    [InlineData("workspaces")]
    [InlineData("workspaces/runs")]
    [InlineData("scratch")]
    public async Task WorkspaceRootsAreNeverMounted(string relative)
    {
        var broad = Path.Combine(_root, relative);
        Directory.CreateDirectory(broad);
        var backend = Backend();

        await CreateRunner(backend).RunAsync(Request(broad), CancellationToken.None);

        Assert.NotEqual(Path.GetFullPath(broad), backend.Created[0].Spec!.Workspace.WorkDir);
    }

    [Fact]
    public async Task NamespaceContainerWithoutGit_IsNeverMounted_ButTheWorktreeInsideIs()
    {
        // plan 015: runs/<namespace>/<id>. Thư mục gộp của namespace không phải worktree nên không được mount.
        var container = Path.Combine(_root, "workspaces", "runs", "tenant-a");
        var worktree = Path.Combine(container, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(worktree);
        File.WriteAllText(Path.Combine(worktree, ".git"), string.Empty);
        var backend = Backend();
        var runner = CreateRunner(backend);

        await runner.RunAsync(Request(container), CancellationToken.None);
        await runner.RunAsync(Request(worktree), CancellationToken.None);

        Assert.NotEqual(Path.GetFullPath(container), backend.Created[0].Spec!.Workspace.WorkDir);
        Assert.Equal(Path.GetFullPath(worktree), backend.Created[1].Spec!.Workspace.WorkDir);
    }

    [Fact]
    public async Task MissingWorkDir_IsAnInvalidOperation()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateRunner(Backend())
                .RunAsync(Request(Path.Combine(_root, "nope")), CancellationToken.None)
        );

        Assert.Contains("does not exist", ex.Message);
    }

    [Fact]
    public async Task GitWorktree_IsDescribedSoTheContainerCanCommit()
    {
        var common = Path.Combine(_root, "repo", ".git");
        Directory.CreateDirectory(Path.Combine(common, "worktrees", "abc123"));
        var runDir = MakeRunDir();
        await File.WriteAllTextAsync(
            Path.Combine(runDir, ".git"),
            "gitdir: " + common.Replace('\\', '/') + "/worktrees/abc123\n"
        );
        var backend = Backend();

        await CreateRunner(backend).RunAsync(Request(runDir), CancellationToken.None);

        var workspace = backend.Created[0].Spec!.Workspace;
        Assert.Equal(Path.GetFullPath(common), workspace.GitCommonDir);
        Assert.Equal("abc123", workspace.GitWorktreeName);
    }

    [Fact]
    public async Task ProductionRefusesNoSandbox_EvenIfSelectedByConfig()
    {
        var backend = Backend(unsandboxed: true);

        await Assert.ThrowsAsync<SandboxPolicyViolationException>(() =>
            CreateRunner(backend, environment: "Production")
                .RunAsync(Request(MakeRunDir()), CancellationToken.None)
        );

        Assert.Empty(backend.Created);
    }

    [Fact]
    public async Task UnknownCliOrAdapter_AndBadTimeout_AreRejectedBeforeAnySandboxIsCreated()
    {
        var backend = Backend();
        var runner = CreateRunner(backend);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync(Request(MakeRunDir()) with { Cli = "nope" }, CancellationToken.None)
        );
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            runner.RunAsync(
                Request(MakeRunDir()) with
                {
                    Timeout = TimeSpan.Zero,
                },
                CancellationToken.None
            )
        );

        Assert.Empty(backend.Created);
    }
}
