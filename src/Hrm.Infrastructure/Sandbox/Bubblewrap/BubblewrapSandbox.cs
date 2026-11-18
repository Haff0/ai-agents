using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox.Bubblewrap;

/// <summary>Truy vấn hệ thống file host; tách ra để dựng argv bubblewrap kiểm thử được trên mọi hệ điều hành.</summary>
public interface IHostPaths
{
    bool Exists(string path);

    /// <summary>Đích của symlink, hoặc null nếu <paramref name="path"/> không phải symlink.</summary>
    string? LinkTarget(string path);

    /// <summary>Đường dẫn thật sau khi theo hết symlink (null nếu không phải symlink hoặc đích không tồn tại).</summary>
    string? ResolveFinal(string path);
}

public sealed class RealHostPaths : IHostPaths
{
    public bool Exists(string path) => Directory.Exists(path) || File.Exists(path);

    public string? LinkTarget(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is { } target)
            {
                return target;
            }

            var dir = new DirectoryInfo(path);
            return dir.LinkTarget;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public string? ResolveFinal(string path)
    {
        try
        {
            var target =
                new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)
                ?? new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true);
            return
                target is not null
                && (File.Exists(target.FullName) || Directory.Exists(target.FullName))
                ? target.FullName
                : null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}

public sealed record BubblewrapRunSpec(
    SandboxWorkspace Workspace,
    SandboxPolicy Policy,
    SandboxCommand Command,
    IReadOnlyList<string> ExtraReadOnlyPaths,
    string? ResolvedExecutableDirectory,
    bool UseSystemdScope
);

/// <summary>Dựng argv của <c>bwrap</c> (và tiền tố <c>systemd-run</c> để ép cgroup khi có). Thuần, không I/O ngoài <see cref="IHostPaths"/>.</summary>
public static class BubblewrapArgsBuilder
{
    public const string SandboxHome = "/tmp/home";

    /// <summary>Biến cần để Worker gọi <c>systemd-run --user</c>; được gỡ khỏi môi trường của CLI bên trong sandbox.</summary>
    public static readonly string[] SystemdBusVariables =
    {
        "XDG_RUNTIME_DIR",
        "DBUS_SESSION_BUS_ADDRESS",
    };

    private static readonly string[] SystemRoots =
    {
        "/usr",
        "/bin",
        "/sbin",
        "/lib",
        "/lib32",
        "/lib64",
        "/libx32",
        "/etc",
        "/proc",
        "/dev",
        "/sys",
        "/tmp",
    };

    /// <summary>Giá trị các biến bus của Worker (chỉ khi có), để truyền cho process systemd-run.</summary>
    public static Dictionary<string, string> SystemdBusEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in SystemdBusVariables)
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
            {
                env[name] = value;
            }
        }

        return env;
    }

    private static readonly string[] SystemPaths =
    {
        "/usr",
        "/bin",
        "/sbin",
        "/lib",
        "/lib32",
        "/lib64",
        "/libx32",
        "/etc/alternatives",
        "/etc/ssl",
        "/etc/ca-certificates",
        "/etc/ld.so.cache",
        "/etc/ld.so.conf",
        "/etc/ld.so.conf.d",
        "/etc/resolv.conf",
        "/etc/hosts",
        "/etc/nsswitch.conf",
        "/etc/localtime",
        "/etc/passwd",
        "/etc/group",
    };

    /// <summary>argv của bwrap (không gồm tên "bwrap" và tiền tố giới hạn).</summary>
    public static List<string> BuildBwrapArgs(BubblewrapRunSpec spec, IHostPaths host)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(host);
        var work = RequireAbsolute(spec.Workspace.WorkDir, "workspace");

        var args = new List<string>();
        AddIsolationFlags(args, spec);
        var exposed = AddSystemPaths(args, host);
        AddWorkspaceBinds(args, spec, work, host);
        AddReadOnlyBinds(args, spec, new(work, exposed), host);

        args.AddRange(new[] { "--chdir", work, "--" });
        args.Add(spec.Command.Executable);
        args.AddRange(spec.Command.Args);
        return args;
    }

    private static void AddIsolationFlags(List<string> args, BubblewrapRunSpec spec)
    {
        args.AddRange(
            new[]
            {
                "--die-with-parent",
                "--new-session",
                "--unshare-user",
                "--unshare-pid",
                "--unshare-ipc",
                "--unshare-uts",
                "--unshare-cgroup-try",
            }
        );

        if (spec.Policy.Network.Mode == SandboxNetworkMode.None)
        {
            args.Add("--unshare-net");
        }

        // Worker cần XDG_RUNTIME_DIR/DBUS_SESSION_BUS_ADDRESS để `systemd-run --user` nói chuyện với systemd của user; CLI thì không.
        foreach (var name in SystemdBusVariables)
        {
            args.AddRange(new[] { "--unsetenv", name });
        }

        args.AddRange(
            new[]
            {
                "--hostname",
                "sandbox",
                "--proc",
                "/proc",
                "--dev",
                "/dev",
                "--tmpfs",
                "/tmp",
                "--dir",
                SandboxHome,
            }
        );
    }

    /// <summary>Phơi các đường dẫn hệ thống chỉ-đọc; trả về danh sách đã phơi.</summary>
    private static List<string> AddSystemPaths(List<string> args, IHostPaths host)
    {
        var exposed = new List<string>();
        foreach (var path in SystemPaths)
        {
            if (!host.Exists(path))
            {
                continue;
            }

            if (host.LinkTarget(path) is { } target)
            {
                // /etc/resolv.conf thường là symlink sang /run/...: đích đó không có trong sandbox nên bind file thật.
                if (
                    path.StartsWith("/etc/", StringComparison.Ordinal)
                    && host.ResolveFinal(path) is { } real
                )
                {
                    args.AddRange(new[] { "--ro-bind", real, path });
                }
                else
                {
                    args.AddRange(new[] { "--symlink", target, path });
                }
            }
            else
            {
                args.AddRange(new[] { "--ro-bind", path, path });
            }

            exposed.Add(path);
        }
        return exposed;
    }

    private static void Bind(List<string> args, string flag, string path)
    {
        RequireAbsolute(path, "đường dẫn mount");
        args.AddRange(new[] { flag, path, path });
    }

    private static void AddWorkspaceBinds(
        List<string> args,
        BubblewrapRunSpec spec,
        string work,
        IHostPaths host
    )
    {
        Bind(args, "--bind", work);
        if (spec.Workspace.GitCommonDir is not { } common)
            return;

        Bind(args, "--bind", common);
        // hooks/config chỉ đọc: CLI không cài được hook/cấu hình git mà Worker (trên host) sẽ chạy/đọc sau này.
        var hooks = common.TrimEnd('/') + "/hooks";
        if (host.Exists(hooks))
        {
            Bind(args, "--ro-bind", hooks);
        }

        var config = common.TrimEnd('/') + "/config";
        if (host.Exists(config))
        {
            Bind(args, "--ro-bind", config);
        }
    }

    /// <summary>Thư mục làm việc trong sandbox và các đường dẫn hệ thống đã phơi sẵn.</summary>
    private sealed record Exposure(string Work, List<string> System);

    private static void AddReadOnlyBinds(
        List<string> args,
        BubblewrapRunSpec spec,
        Exposure exposure,
        IHostPaths host
    )
    {
        var (work, exposed) = exposure;
        var readOnly = new List<string>();
        readOnly.AddRange(spec.ExtraReadOnlyPaths);
        readOnly.AddRange(spec.Policy.ReadOnlyMounts.Select(m => m.HostPath));
        if (
            ExposableExecutableDirectory(spec.ResolvedExecutableDirectory) is { } exeDir
            && !IsUnder(exeDir, exposed)
        )
        {
            readOnly.Add(exeDir);
        }

        foreach (
            var path in readOnly
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.Ordinal)
        )
        {
            RequireAbsolute(path, "mount chỉ-đọc");
            // Không cho phép cấu hình phơi cả host hoặc mount lại workspace/.git, kể cả từ thư mục cha.
            if (
                ContainsPath(path, work)
                || spec.Workspace.GitCommonDir is { } git && ContainsPath(path, git)
            )
            {
                throw new SandboxPolicyViolationException(
                    "Mount chỉ-đọc không được bao trùm hoặc ghi đè workspace/.git."
                );
            }

            if (host.Exists(path))
            {
                Bind(args, "--ro-bind", path);
            }
        }
    }

    /// <summary>
    /// Thư mục chứa CLI có được phơi chỉ-đọc không. Không bao giờ phơi gốc <c>/</c>, thư mục cấp 1 (<c>/opt</c>, <c>/home</c>...)
    /// hay đường dẫn hệ thống đã được phơi sẵn: executable như <c>/bin/sh</c> từng làm heuristic ".../bin ⇒ lấy cha" trả về
    /// <c>/</c> và bind chỉ-đọc toàn bộ filesystem của host vào sandbox.
    /// </summary>
    public static string? ExposableExecutableDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !directory.StartsWith('/'))
        {
            return null;
        }

        var trimmed = directory.TrimEnd('/');
        var depth = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
        if (depth < 2)
        {
            return null;
        }

        foreach (var system in SystemRoots)
        {
            if (
                string.Equals(trimmed, system, StringComparison.Ordinal)
                || trimmed.StartsWith(system + "/", StringComparison.Ordinal)
            )
            {
                return null;
            }
        }

        return trimmed;
    }

    /// <summary>Tiền tố <c>systemd-run --user --scope</c> ép RAM/process/CPU bằng cgroup v2 (không gồm tên lệnh).</summary>
    public static List<string> BuildSystemdScopeArgs(SandboxPolicy policy)
    {
        var inv = CultureInfo.InvariantCulture;
        return new List<string>
        {
            "--user",
            "--scope",
            "--quiet",
            "--collect",
            "-p",
            "MemoryMax=" + policy.MemoryMb.ToString(inv) + "M",
            "-p",
            "MemorySwapMax=0",
            "-p",
            "TasksMax=" + policy.MaxProcesses.ToString(inv),
            "-p",
            "CPUQuota=" + Math.Max(1, (int)Math.Round(policy.Cpu * 100)).ToString(inv) + "%",
            "--",
        };
    }

    /// <summary>Biến môi trường bổ sung bên trong sandbox (HOME riêng trong tmpfs, danh tính git, bỏ prompt).</summary>
    public static Dictionary<string, string> SandboxEnvironment(SandboxOptions options) =>
        new(StringComparer.Ordinal)
        {
            ["HOME"] = SandboxHome,
            ["TMPDIR"] = "/tmp",
            ["GIT_AUTHOR_NAME"] = options.GitUserName,
            ["GIT_COMMITTER_NAME"] = options.GitUserName,
            ["GIT_AUTHOR_EMAIL"] = options.GitUserEmail,
            ["GIT_COMMITTER_EMAIL"] = options.GitUserEmail,
            ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = "safe.directory",
            ["GIT_CONFIG_VALUE_0"] = "*",
            ["GIT_TERMINAL_PROMPT"] = "0",
        };

    private static string RequireAbsolute(string path, string what)
    {
        if (
            string.IsNullOrWhiteSpace(path)
            || !path.StartsWith('/')
            || path == "/"
            || path.Contains('\0')
            || path.Contains('\n')
            || path.Contains('\r')
            || path.Split('/').Skip(1).Any(part => part is "." or ".." or "")
        )
        {
            throw new SandboxPolicyViolationException(
                $"Đường dẫn {what} phải tuyệt đối, không là root và không chứa . / ..."
            );
        }

        return path;
    }

    private static bool ContainsPath(string a, string b) =>
        string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.Ordinal)
        || a.StartsWith(b.TrimEnd('/') + "/", StringComparison.Ordinal)
        || b.StartsWith(a.TrimEnd('/') + "/", StringComparison.Ordinal);

    private static bool IsUnder(string path, IEnumerable<string> roots) =>
        roots.Any(root =>
            string.Equals(path, root, StringComparison.Ordinal)
            || path.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal)
        );
}

/// <summary>Chạy CLI trong namespace do bubblewrap tạo (Linux, không cần root/Docker).</summary>
public sealed class BubblewrapSandbox : ISandbox
{
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly ILogger _logger;
    private readonly bool _useSystemdScope;
    private readonly IHostPaths _host;
    private SandboxSpec? _spec;

    public BubblewrapSandbox(
        IOptionsMonitor<SandboxOptions> options,
        ILogger logger,
        bool useSystemdScope,
        IHostPaths? host = null
    )
    {
        _options = options;
        _logger = logger;
        _useSystemdScope = useSystemdScope;
        _host = host ?? new RealHostPaths();
    }

    public string BackendName => SandboxBackendNames.Bubblewrap;

    public Task PrepareAsync(SandboxSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Policy.Validate();
        if (!Directory.Exists(spec.Workspace.WorkDir))
        {
            throw new SandboxUnavailableException(
                $"Workspace '{spec.Workspace.WorkDir}' không tồn tại."
            );
        }

        _spec = spec;
        return Task.CompletedTask;
    }

    public async Task<SandboxRunResult> RunAsync(SandboxCommand command, CancellationToken ct)
    {
        var spec =
            _spec
            ?? throw new InvalidOperationException("PrepareAsync must be called before RunAsync.");
        var options = _options.CurrentValue;
        var policy = spec.Policy;

        var (file, args) = BuildLaunchCommand(spec, command, options);
        var hostSpec = new HostProcessSpec(
            file,
            args,
            spec.Workspace.WorkDir,
            HostEnvironmentBuilder.Build(spec, LaunchEnvironment(options)),
            command.StdinText,
            command.MaxOutputBytes,
            TimeSpan.FromSeconds(policy.TimeoutSec)
        )
        {
            ObserveOutput = command.ObserveOutput,
        };
        var hooks = new HostProcessHooks
        {
            DiskWatchDirs = new[] { spec.Workspace.WorkDir },
            DiskLimitBytes = policy.DiskMb * 1024L * 1024L,
            DiskCheckInterval = TimeSpan.FromSeconds(Math.Max(1, options.DiskCheckIntervalSeconds)),
        };

        var result = await HostProcessExecutor
            .RunAsync(hostSpec, hooks, _logger, ct)
            .ConfigureAwait(false);

        // 137 = SIGKILL: với cgroup MemoryMax thường là OOM killer; chỉ gắn cờ khi có giới hạn cgroup.
        if (
            _useSystemdScope
            && result.ExitCode == 137
            && !result.TimedOut
            && !result.DiskLimitExceeded
        )
        {
            result = result with { OutOfMemory = true };
        }

        return result;
    }

    /// <summary>Lệnh khởi chạy: <c>systemd-run ... bwrap ...</c> khi dùng scope, ngược lại chạy thẳng <c>bwrap</c>.</summary>
    private (string File, List<string> Args) BuildLaunchCommand(
        SandboxSpec spec,
        SandboxCommand command,
        SandboxOptions options
    )
    {
        var runSpec = new BubblewrapRunSpec(
            spec.Workspace,
            spec.Policy,
            command,
            options.Bubblewrap.ExtraReadOnlyPaths,
            ResolveExecutableDirectory(command.Executable),
            _useSystemdScope
        );

        var bwrapArgs = BubblewrapArgsBuilder.BuildBwrapArgs(runSpec, _host);
        if (!_useSystemdScope)
            return (options.Bubblewrap.Executable, bwrapArgs);

        var args = BubblewrapArgsBuilder.BuildSystemdScopeArgs(spec.Policy);
        args.Add(options.Bubblewrap.Executable);
        args.AddRange(bwrapArgs);
        return ("systemd-run", args);
    }

    // Môi trường process host được dựng lại từ whitelist nên không còn XDG_RUNTIME_DIR/DBUS_SESSION_BUS_ADDRESS:
    // không có chúng systemd-run báo "Failed to connect to bus: No medium found". Bwrap gỡ chúng khỏi môi trường của CLI.
    private Dictionary<string, string> LaunchEnvironment(SandboxOptions options)
    {
        var overrides = BubblewrapArgsBuilder.SandboxEnvironment(options);
        if (_useSystemdScope)
        {
            foreach (var (name, value) in BubblewrapArgsBuilder.SystemdBusEnvironment())
            {
                overrides[name] = value;
            }
        }
        return overrides;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Thư mục chứa executable (nếu nằm ngoài các đường dẫn hệ thống) để phơi chỉ-đọc: gốc cài đặt khi nó là .../bin.</summary>
    private static string? ResolveExecutableDirectory(string executable)
    {
        var path = FindExecutable(executable);

        if (path is null)
        {
            return null;
        }

        try
        {
            var resolved =
                new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
            var dir = Path.GetDirectoryName(resolved);
            var binDir = Path.GetDirectoryName(path);
            // npm/nvm: .../prefix/bin/claude -> .../prefix/lib/node_modules/...; phơi cả prefix.
            if (
                binDir is not null
                && string.Equals(Path.GetFileName(binDir), "bin", StringComparison.Ordinal)
            )
            {
                return Path.GetDirectoryName(binDir);
            }

            return dir;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? FindExecutable(string executable)
    {
        if (Path.IsPathRooted(executable))
        {
            return executable;
        }

        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, executable);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}

public sealed class BubblewrapSandboxBackend : ISandboxBackend
{
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly ILoggerFactory _loggerFactory;
    private bool _useSystemdScope;

    public BubblewrapSandboxBackend(
        IOptionsMonitor<SandboxOptions> options,
        ILoggerFactory loggerFactory
    )
    {
        _options = options;
        _loggerFactory = loggerFactory;
    }

    public string Name => SandboxBackendNames.Bubblewrap;

    public bool IsUnsandboxed => false;

    public string Limitations =>
        "Chỉ Linux; cần user namespace không bị chặn (Ubuntu 24.04 có thể cần sysctl kernel.apparmor_restrict_unprivileged_userns=0). "
        + "Mạng: chỉ chế độ None được cưỡng chế (--unshare-net); Allowlist dùng chung mạng host nên KHÔNG lọc được domain. "
        + "RAM/process/CPU chỉ được ép khi có systemd --user (cgroup v2); thiếu thì chỉ có giới hạn đĩa (watchdog) và dọn cây process.";

    public async Task<SandboxAvailability> CheckAvailabilityAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux())
        {
            return SandboxAvailability.Unavailable("chỉ chạy trên Linux");
        }

        var options = _options.CurrentValue;
        var bw = options.Bubblewrap;
        var timeout = TimeSpan.FromSeconds(15);
        var probeDir = Path.Combine(
            Path.GetFullPath(options.ScratchRoot),
            "probe-" + Guid.NewGuid().ToString("N")
        );

        try
        {
            Directory.CreateDirectory(probeDir);

            // Dò bằng đúng đường chạy thật (argv dựng bởi builder + môi trường đã lọc), không phải một lệnh `true` riêng lẻ:
            // lần trước probe `systemd-run` chạy với môi trường đầy đủ nên đạt, còn run thật mất XDG_RUNTIME_DIR và hỏng.
            var command = new SandboxCommand("/bin/sh", new[] { "-c", "echo ok" }, null, 1024);
            var bwrapArgs = BubblewrapArgsBuilder.BuildBwrapArgs(
                new BubblewrapRunSpec(
                    new SandboxWorkspace(probeDir),
                    ProbePolicy,
                    command,
                    Array.Empty<string>(),
                    null,
                    false
                ),
                new RealHostPaths()
            );

            var plain = await ProcessProbe
                .RunAsync(bw.Executable, bwrapArgs, timeout, ct, ProbeEnvironment(withBus: false))
                .ConfigureAwait(false);
            if (!plain.Ok || !plain.StdOut.Contains("ok", StringComparison.Ordinal))
            {
                return SandboxAvailability.Unavailable(
                    $"bwrap không chạy được sandbox thử: {plain.Summary}"
                );
            }

            var caps =
                SandboxCapabilities.FilesystemIsolation
                | SandboxCapabilities.NetworkIsolation
                | SandboxCapabilities.EnvironmentIsolation
                | SandboxCapabilities.DiskLimit
                | SandboxCapabilities.KillTreeOnDispose;
            var detail = "bubblewrap";

            _useSystemdScope = false;
            if (bw.UseSystemdScope)
            {
                var scope = await ProbeSystemdScopeAsync(bw.Executable, bwrapArgs, timeout, ct)
                    .ConfigureAwait(false);
                _useSystemdScope = scope.Enabled;
                caps |= scope.Capabilities;
                detail += scope.Detail;
            }
            return new SandboxAvailability(true, detail, caps);
        }
        finally
        {
            DeleteProbeDir(probeDir);
        }
    }

    private sealed record ScopeProbe(bool Enabled, SandboxCapabilities Capabilities, string Detail);

    /// <summary>
    /// Giới hạn có thật sự được áp lên cgroup (controller memory/pids/cpu được uỷ quyền cho user) hay systemd chỉ chấp nhận cho có?
    /// Chỉ bật scope khi cgroup ép được ít nhất một giới hạn và cả <c>systemd-run + bwrap</c> chạy được.
    /// </summary>
    private async Task<ScopeProbe> ProbeSystemdScopeAsync(
        string bwrapExecutable,
        IReadOnlyList<string> bwrapArgs,
        TimeSpan timeout,
        CancellationToken ct
    )
    {
        var busEnv = ProbeEnvironment(withBus: true);
        var scopeArgs = BubblewrapArgsBuilder.BuildSystemdScopeArgs(ProbePolicy);

        var cgroupArgs = new List<string>(scopeArgs) { "/bin/sh", "-c", CgroupProbeScript };
        var cgroup = await ProcessProbe
            .RunAsync("systemd-run", cgroupArgs, timeout, ct, busEnv)
            .ConfigureAwait(false);
        if (!cgroup.Ok)
        {
            return new ScopeProbe(
                false,
                SandboxCapabilities.None,
                $" (không có systemd --user scope: {cgroup.Summary})"
            );
        }

        var enforced = ParseCgroupLimits(cgroup.StdOut, ProbePolicy);
        if (enforced == SandboxCapabilities.None)
        {
            return new ScopeProbe(
                false,
                SandboxCapabilities.None,
                " (cgroup của user không ép được RAM/process/CPU)"
            );
        }

        var comboArgs = new List<string>(scopeArgs) { bwrapExecutable };
        comboArgs.AddRange(bwrapArgs);
        var combined = await ProcessProbe
            .RunAsync("systemd-run", comboArgs, timeout, ct, busEnv)
            .ConfigureAwait(false);
        return combined.Ok && combined.StdOut.Contains("ok", StringComparison.Ordinal)
            ? new ScopeProbe(true, enforced, $" + systemd cgroup ({enforced})")
            : new ScopeProbe(
                false,
                SandboxCapabilities.None,
                $" (systemd-run + bwrap lỗi: {combined.Summary})"
            );
    }

    private static void DeleteProbeDir(string probeDir)
    {
        try
        {
            if (Directory.Exists(probeDir))
            {
                Directory.Delete(probeDir, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // reaper sẽ dọn
        }
    }

    /// <summary>Policy dùng cho probe: giá trị khác nhau, nhận ra được trong cgroup.</summary>
    internal static readonly SandboxPolicy ProbePolicy = new(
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

    /// <summary>Đọc giá trị cgroup của scope hiện tại (v2): in ra pids/mem/cpu mà systemd đã áp.</summary>
    internal const string CgroupProbeScript =
        "p=$(sed -n 's/^0:://p' /proc/self/cgroup); c=/sys/fs/cgroup$p; "
        + "echo pids=$(cat $c/pids.max 2>/dev/null); echo mem=$(cat $c/memory.max 2>/dev/null); echo cpu=$(cat $c/cpu.max 2>/dev/null)";

    /// <summary>Những giới hạn mà đầu ra của <see cref="CgroupProbeScript"/> chứng minh là thật sự được cgroup ép.</summary>
    public static SandboxCapabilities ParseCgroupLimits(string output, SandboxPolicy policy)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (
            var line in output.Split(
                '\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
        )
        {
            var index = line.IndexOf('=');
            if (index > 0)
            {
                values[line[..index]] = line[(index + 1)..].Trim();
            }
        }

        var caps = SandboxCapabilities.None;
        var inv = CultureInfo.InvariantCulture;
        if (values.TryGetValue("pids", out var pids) && pids == policy.MaxProcesses.ToString(inv))
        {
            caps |= SandboxCapabilities.ProcessLimit;
        }

        if (
            values.TryGetValue("mem", out var mem)
            && mem == (policy.MemoryMb * 1024L * 1024L).ToString(inv)
        )
        {
            caps |= SandboxCapabilities.MemoryLimit;
        }

        var quota = (long)Math.Round(policy.Cpu * 100_000);
        if (
            values.TryGetValue("cpu", out var cpu)
            && cpu.StartsWith(quota.ToString(inv) + " ", StringComparison.Ordinal)
        )
        {
            caps |= SandboxCapabilities.CpuLimit;
        }

        return caps;
    }

    /// <summary>Môi trường process host của probe: giống hệt run thật (biến nền + biến bus của systemd khi cần).</summary>
    private static Dictionary<string, string> ProbeEnvironment(bool withBus)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in ConnectAI.Cli.ProcessAiCliRunner.BaselineEnvVars)
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
            {
                env[name] = value;
            }
        }

        if (withBus)
        {
            foreach (var (name, value) in BubblewrapArgsBuilder.SystemdBusEnvironment())
            {
                env[name] = value;
            }
        }

        return env;
    }

    public ISandbox Create() =>
        new BubblewrapSandbox(
            _options,
            _loggerFactory.CreateLogger<BubblewrapSandbox>(),
            _useSystemdScope
        );
}

/// <summary>Chạy công cụ ngoài ngắn hạn để dò khả dụng (không qua shell).</summary>
public static class ProcessProbe
{
    /// <param name="environment">Khác null ⇒ process con chỉ nhận đúng các biến này (không thừa kế môi trường của Worker).</param>
    public static async Task<Docker.DockerCliResult> RunAsync(
        string file,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null
    )
    {
        var psi = BuildStartInfo(file, args, environment);
        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            return new Docker.DockerCliResult(
                -1,
                string.Empty,
                $"không chạy được '{file}': {ex.Message}"
            );
        }

        process.StandardInput.Close();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
        var stderr = process.StandardError.ReadToEndAsync(cts.Token);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return new Docker.DockerCliResult(
                process.ExitCode,
                await stdout.ConfigureAwait(false),
                await stderr.ConfigureAwait(false)
            );
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }

            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return new Docker.DockerCliResult(-1, string.Empty, "timeout");
        }
    }

    private static ProcessStartInfo BuildStartInfo(
        string file,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string>? environment
    )
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        if (environment is not null)
        {
            psi.Environment.Clear();
            foreach (var (key, value) in environment)
            {
                psi.Environment[key] = value;
            }
        }
        return psi;
    }
}
