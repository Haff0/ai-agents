using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Sandbox;

/// <summary>Fake CLI: chạy "prompt" như một dòng lệnh shell (cmd.exe /c trên Windows, /bin/sh -c nơi khác).</summary>
public sealed class ShellAdapter : IAiCliAdapter
{
    public const string CliName = "shell";

    private readonly bool _unix;

    public ShellAdapter(bool linuxShell = false) => _unix = linuxShell;

    public string Name => CliName;

    public AiCliInvocation Build(AiCliRequest request, AiCliProviderOptions options)
    {
        var (exe, flag) =
            OperatingSystem.IsWindows() && !_unix ? ("cmd.exe", "/c") : ("/bin/sh", "-c");
        return new AiCliInvocation(
            exe,
            new[] { flag, request.Prompt },
            null,
            new Dictionary<string, string>()
        );
    }
}

/// <summary>Dựng SandboxedAiCliRunner thật với backend thật và thư mục workspace riêng cho mỗi test.</summary>
public sealed class RealRunnerHarness : IDisposable
{
    public RealRunnerHarness(
        Func<IOptionsMonitor<SandboxOptions>, ISandboxBackend> backendFactory,
        Action<SandboxOptions>? configure = null,
        string environment = "Development",
        bool linuxShell = false,
        params string[] envWhitelist
    )
    {
        Root = Path.Combine(Path.GetTempPath(), "hrm-sbx-real-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        WorkDir = Path.Combine(Root, "workspaces", "runs", "r1");
        Directory.CreateDirectory(WorkDir);
        // Giống worktree thật: dưới gốc workspace chỉ thư mục có .git mới được mount.
        File.WriteAllText(Path.Combine(WorkDir, ".git"), string.Empty);

        Options = new SandboxOptions
        {
            ScratchRoot = Path.Combine(Root, "scratch"),
            DiskCheckIntervalSeconds = 1,
            AllowNoSandbox = true,
        };
        configure?.Invoke(Options);

        var monitor = new StaticOptionsMonitor<SandboxOptions>(Options);
        _linuxShell = linuxShell;
        Backend = backendFactory(monitor);
        Options.Backend = Backend.Name;

        AiCli = new AiCliOptions();
        var ai = AiCli;
        ai.Providers[ShellAdapter.CliName] = new AiCliProviderOptions
        {
            EnvWhitelist = envWhitelist.ToList(),
        };
        // CLI "shell" không có domain nhà cung cấp ⇒ policy Network.None (mặc định chặn).
        Runner = new SandboxedAiCliRunner(
            new StaticOptionsMonitor<AiCliOptions>(ai),
            monitor,
            Microsoft.Extensions.Options.Options.Create(
                new WorkspaceOptions { RootPath = Path.Combine(Root, "workspaces") }
            ),
            new IAiCliAdapter[] { new ShellAdapter(linuxShell) },
            new SandboxBackendSelector(
                new[] { Backend },
                monitor,
                new SandboxEnvironment(environment),
                NullLogger<SandboxBackendSelector>.Instance
            ),
            NullLogger<SandboxedAiCliRunner>.Instance
        );
    }

    private readonly bool _linuxShell;

    public string Root { get; }

    public string WorkDir { get; }

    public SandboxOptions Options { get; }

    public AiCliOptions AiCli { get; }

    public ISandboxBackend Backend { get; }

    public SandboxedAiCliRunner Runner { get; }

    /// <summary>Dòng lệnh khác nhau cho cmd.exe và sh.</summary>
    public AiCliRequest Script(
        string windows,
        string unix,
        TimeSpan? timeout = null,
        ModelTier tier = ModelTier.T1,
        IReadOnlyDictionary<string, string>? env = null
    ) =>
        new(
            ShellAdapter.CliName,
            "m",
            OperatingSystem.IsWindows() && !_linuxShell ? windows : unix,
            WorkDir,
            timeout ?? TimeSpan.FromSeconds(30),
            Env: env,
            ExecutionHints: new SandboxHint(tier)
        );

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
