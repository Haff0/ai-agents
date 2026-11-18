using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox.Docker;

/// <summary>Một kết nối ra ngoài bị proxy lọc domain chặn.</summary>
public sealed record BlockedConnection(string Host, int Port, string Reason);

/// <summary>Mạng nội bộ + proxy lọc domain của một run (Phase 3). Dispose luôn gỡ proxy và mạng.</summary>
public sealed class DockerEgressSession : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<BlockedConnection>>> _collect;
    private readonly Func<ValueTask> _dispose;

    public DockerEgressSession(
        string network,
        string proxyUrl,
        Func<CancellationToken, Task<IReadOnlyList<BlockedConnection>>> collectBlocked,
        Func<ValueTask> dispose
    )
    {
        Network = network;
        ProxyUrl = proxyUrl;
        _collect = collectBlocked;
        _dispose = dispose;
    }

    public string Network { get; }

    public string ProxyUrl { get; }

    public Task<IReadOnlyList<BlockedConnection>> CollectBlockedAsync(CancellationToken ct) =>
        _collect(ct);

    public ValueTask DisposeAsync() => _dispose();
}

public interface IDockerEgress
{
    Task<DockerEgressSession> StartAsync(
        string runId,
        IReadOnlyList<string> allowedDomains,
        long deadlineUnix,
        CancellationToken ct
    );
}

/// <summary>Chọn uid:gid chạy trong container: không bao giờ root; Linux dùng uid của Worker để ghi được workspace.</summary>
public static class DockerUser
{
    public const string Fallback = "10001:10001";

    public static string Resolve(string? configured)
    {
        if (
            !string.IsNullOrWhiteSpace(configured)
            && !string.Equals(configured, "auto", StringComparison.OrdinalIgnoreCase)
        )
        {
            return configured.Trim();
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            try
            {
                var uid = GetEuid();
                var gid = GetEgid();
                if (uid != 0)
                {
                    return string.Create(
                        CultureInfo.InvariantCulture,
                        $"{uid}:{(gid == 0 ? uid : gid)}"
                    );
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            { }
        }

        return Fallback;
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEuid();

    [DllImport("libc", EntryPoint = "getegid")]
    private static extern uint GetEgid();
}

/// <summary>
/// Chạy CLI trong một container dùng một lần: `docker run` attached (stdin/stdout/stderr qua pipe), rootfs chỉ đọc,
/// giới hạn tài nguyên bằng cgroup, container luôn bị `rm -f` khi timeout/huỷ/dispose.
/// </summary>
public sealed partial class DockerSandbox : ISandbox
{
    private const int StartupAllowanceSeconds = 15;
    private const int DeadlineMarginSeconds = 120;

    private readonly IDockerCli _docker;
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly IDockerEgress? _egress;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly IHostProcessRunner _processes;

    private SandboxSpec? _spec;
    private string? _containerName;
    private string _user = DockerUser.Fallback;
    private long _deadlineUnix;
    private DockerEgressSession? _egressSession;
    private int _disposed;

    public DockerSandbox(
        IDockerCli docker,
        IOptionsMonitor<SandboxOptions> options,
        IDockerEgress? egress,
        ILogger logger,
        TimeProvider? timeProvider = null,
        IHostProcessRunner? processRunner = null
    )
    {
        _docker = docker;
        _options = options;
        _egress = egress;
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
        _processes = processRunner ?? DefaultHostProcessRunner.Instance;
    }

    public string BackendName => SandboxBackendNames.Docker;

    /// <summary>Tên container của run hiện tại (null trước PrepareAsync). Dùng cho test/chẩn đoán.</summary>
    public string? ContainerName => _containerName;

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex RunIdRegex();

    public async Task PrepareAsync(SandboxSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Policy.Validate();
        if (!RunIdRegex().IsMatch(spec.RunId))
        {
            throw new SandboxPolicyViolationException($"RunId '{spec.RunId}' không hợp lệ.");
        }

        var options = _options.CurrentValue;
        _spec = spec;
        _user = DockerUser.Resolve(options.Docker.User);
        _containerName = "hrm-sbx-" + spec.RunId;
        _deadlineUnix =
            _time.GetUtcNow().ToUnixTimeSeconds()
            + spec.Policy.TimeoutSec
            + StartupAllowanceSeconds
            + DeadlineMarginSeconds;

        if (!Directory.Exists(spec.Workspace.WorkDir))
        {
            throw new SandboxUnavailableException(
                $"Workspace '{spec.Workspace.WorkDir}' không tồn tại."
            );
        }

        EnsureGitMountSources(spec.Workspace);

        if (spec.Policy.Network.Mode == SandboxNetworkMode.Allowlist)
        {
            if (_egress is null)
            {
                throw new SandboxUnavailableException(
                    "Policy cần mạng allowlist nhưng Docker backend chưa có proxy lọc domain; đặt policy Network.None hoặc bật egress proxy."
                );
            }

            _egressSession = await _egress
                .StartAsync(spec.RunId, spec.Policy.Network.AllowedDomains, _deadlineUnix, ct)
                .ConfigureAwait(false);
        }
    }

    public async Task<SandboxRunResult> RunAsync(SandboxCommand command, CancellationToken ct)
    {
        var spec =
            _spec
            ?? throw new InvalidOperationException("PrepareAsync must be called before RunAsync.");
        var options = _options.CurrentValue;
        var policy = spec.Policy;

        var args = DockerRunArgsBuilder.Build(BuildRunSpec(spec, command, options));
        var clientEnv = ClientEnvironment(spec);

        var hostSpec = new HostProcessSpec(
            _docker.Executable,
            args,
            spec.Workspace.WorkDir,
            clientEnv,
            command.StdinText,
            command.MaxOutputBytes,
            TimeSpan.FromSeconds(policy.TimeoutSec + StartupAllowanceSeconds)
        )
        {
            ObserveOutput = command.ObserveOutput,
        };
        var hooks = new HostProcessHooks
        {
            OnAbort = () => RemoveContainerAsync("run aborted"),
            DiskWatchDirs = new[] { spec.Workspace.WorkDir },
            DiskLimitBytes = policy.DiskMb * 1024L * 1024L,
            DiskCheckInterval = TimeSpan.FromSeconds(Math.Max(1, options.DiskCheckIntervalSeconds)),
        };

        var result = await _processes.RunAsync(hostSpec, hooks, _logger, ct).ConfigureAwait(false);

        if (
            result.ExitCode != 0
            && !result.TimedOut
            && !result.DiskLimitExceeded
            && await WasOomKilledAsync().ConfigureAwait(false)
        )
        {
            result = result with { OutOfMemory = true };
        }

        return result;
    }

    private DockerRunSpec BuildRunSpec(
        SandboxSpec spec,
        SandboxCommand command,
        SandboxOptions options
    )
    {
        var policy = spec.Policy;
        var secretNames = policy.Env.Select(e => e.Name).ToList();
        var staticEnv = options
            .Docker.ExtraEnv.Where(kv => !secretNames.Contains(kv.Key, StringComparer.Ordinal))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        // Worker chạy trong container: nguồn bind mount phải là đường dẫn host mà daemon phân giải được.
        var mappings = options.Docker.PathMappings;
        var workspace = spec.Workspace with
        {
            WorkDir = DockerPathMapper.Map(spec.Workspace.WorkDir, mappings),
            GitCommonDir = spec.Workspace.GitCommonDir is { } common
                ? DockerPathMapper.Map(common, mappings)
                : null,
        };
        var mountedPolicy = policy with
        {
            ReadOnlyMounts = policy
                .ReadOnlyMounts.Select(m =>
                    m with
                    {
                        HostPath = DockerPathMapper.Map(m.HostPath, mappings),
                    }
                )
                .ToList(),
        };

        return new DockerRunSpec(
            _containerName!,
            options.Docker.Image,
            spec.RunId,
            _user,
            workspace,
            mountedPolicy,
            command,
            _egressSession?.Network ?? "none",
            _egressSession?.ProxyUrl,
            _deadlineUnix,
            Environment.MachineName
                + ":"
                + Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            secretNames,
            staticEnv,
            options.Docker.UseTimeoutBackstop,
            options.Docker.BackstopGraceSeconds,
            options.GitUserName,
            options.GitUserEmail
        );
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await RemoveContainerAsync("dispose").ConfigureAwait(false);

        if (_egressSession is { } session)
        {
            await LogBlockedConnectionsAsync(session).ConfigureAwait(false);
            await ReleaseEgressAsync(session).ConfigureAwait(false);
        }
    }

    private async Task LogBlockedConnectionsAsync(DockerEgressSession session)
    {
        try
        {
            var blocked = await session
                .CollectBlockedAsync(CancellationToken.None)
                .ConfigureAwait(false);
            foreach (var item in blocked.DistinctBy(b => (b.Host, b.Port)))
            {
                _logger.LogWarning(
                    "Sandbox run {RunId}: kết nối tới {Host}:{Port} bị chặn ({Reason})",
                    _spec?.RunId,
                    item.Host,
                    item.Port,
                    item.Reason
                );
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Không đọc được log chặn mạng của run {RunId}", _spec?.RunId);
        }
    }

    private async Task ReleaseEgressAsync(DockerEgressSession session)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(
                ex,
                "Không gỡ được mạng/proxy của run {RunId}; reaper sẽ dọn",
                _spec?.RunId
            );
        }
    }

    private static IReadOnlyDictionary<string, string> ClientEnvironment(SandboxSpec spec)
    {
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (
            var name in new[]
            {
                "DOCKER_HOST",
                "DOCKER_CONTEXT",
                "DOCKER_CONFIG",
                "DOCKER_TLS_VERIFY",
                "DOCKER_CERT_PATH",
                "DOCKER_API_VERSION",
            }
        )
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value))
            {
                overrides[name] = value;
            }
        }

        return HostEnvironmentBuilder.Build(spec, overrides);
    }

    private static void EnsureGitMountSources(SandboxWorkspace workspace)
    {
        if (workspace.GitCommonDir is not { } common)
        {
            return;
        }

        // hooks/config được mount chỉ-đọc chồng lên .git chung; bind mount cần nguồn tồn tại.
        Directory.CreateDirectory(Path.Combine(common, "hooks"));
        if (!File.Exists(Path.Combine(common, "config")))
        {
            throw new SandboxUnavailableException($"Thư mục git '{common}' không có file config.");
        }
    }

    private async Task<bool> WasOomKilledAsync()
    {
        if (_containerName is null)
        {
            return false;
        }

        try
        {
            var inspect = await _docker
                .RunAsync(
                    new[] { "inspect", "--format", "{{.State.OOMKilled}}", _containerName },
                    CancellationToken.None,
                    TimeSpan.FromSeconds(10)
                )
                .ConfigureAwait(false);
            return inspect.Ok
                && string.Equals(inspect.StdOut.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    private async Task RemoveContainerAsync(string reason)
    {
        if (_containerName is null)
        {
            return;
        }

        try
        {
            var timeout = TimeSpan.FromSeconds(
                Math.Max(5, _options.CurrentValue.Docker.ControlCommandTimeoutSeconds)
            );
            var result = await _docker
                .RunAsync(
                    new[] { "rm", "--force", "--volumes", _containerName },
                    CancellationToken.None,
                    timeout
                )
                .ConfigureAwait(false);
            if (
                !result.Ok
                && !result.Summary.Contains("No such container", StringComparison.OrdinalIgnoreCase)
            )
            {
                _logger.LogWarning(
                    "docker rm {Container} ({Reason}) thất bại: {Detail}",
                    _containerName,
                    reason,
                    result.Summary
                );
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(
                ex,
                "docker rm {Container} ({Reason}) lỗi; reaper sẽ dọn",
                _containerName,
                reason
            );
        }
    }
}

public sealed class DockerSandboxBackend : ISandboxBackend
{
    private readonly IDockerCli _docker;
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly IDockerEgress? _egress;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IHostProcessRunner? _processRunner;

    public DockerSandboxBackend(
        IDockerCli docker,
        IOptionsMonitor<SandboxOptions> options,
        ILoggerFactory loggerFactory,
        IDockerEgress? egress = null,
        IHostProcessRunner? processRunner = null
    )
    {
        _docker = docker;
        _options = options;
        _loggerFactory = loggerFactory;
        _egress = egress;
        _processRunner = processRunner;
    }

    public string Name => SandboxBackendNames.Docker;

    public bool IsUnsandboxed => false;

    public string Limitations =>
        "Chỉ hỗ trợ Linux container (Docker Desktop Windows/macOS dùng Linux container; Windows container chưa hỗ trợ). "
        + "Worker cần quyền gọi docker (không mount docker.sock vào sandbox). Thư mục .git chung của repo được mount ghi được "
        + "(hooks/config chỉ đọc), nên CLI có thể làm hỏng nhánh khác trong clone cache. Chỉ xác thực bằng API key qua biến môi trường.";

    public async Task<SandboxAvailability> CheckAvailabilityAsync(CancellationToken ct)
    {
        var docker = _options.CurrentValue.Docker;
        var version = await _docker
            .RunAsync(
                new[] { "version", "--format", "{{.Server.Os}}|{{.Server.Version}}" },
                ct,
                TimeSpan.FromSeconds(15)
            )
            .ConfigureAwait(false);
        if (!version.Ok)
        {
            return SandboxAvailability.Unavailable(
                $"docker daemon không phản hồi: {version.Summary}"
            );
        }

        var parts = version.StdOut.Trim().Split('|');
        if (
            parts.Length > 0
            && string.Equals(parts[0], "windows", StringComparison.OrdinalIgnoreCase)
        )
        {
            return SandboxAvailability.Unavailable(
                "docker đang ở chế độ Windows container; backend chỉ hỗ trợ Linux container"
            );
        }

        var image = await _docker
            .RunAsync(
                new[] { "image", "inspect", "--format", "{{.Id}}", docker.Image },
                ct,
                TimeSpan.FromSeconds(15)
            )
            .ConfigureAwait(false);
        if (!image.Ok)
        {
            return SandboxAvailability.Unavailable(
                $"chưa có ảnh '{docker.Image}' (dựng: docker build -f docker/ai-cli-runner/Dockerfile -t {docker.Image} .)"
            );
        }

        var caps =
            SandboxCapabilities.FilesystemIsolation
            | SandboxCapabilities.NetworkIsolation
            | SandboxCapabilities.EnvironmentIsolation
            | SandboxCapabilities.ProcessLimit
            | SandboxCapabilities.MemoryLimit
            | SandboxCapabilities.CpuLimit
            | SandboxCapabilities.DiskLimit
            | SandboxCapabilities.KillTreeOnDispose;
        if (_egress is not null)
        {
            caps |= SandboxCapabilities.NetworkAllowlist;
        }

        return new SandboxAvailability(
            true,
            $"docker {(parts.Length > 1 ? parts[1] : "?")}, ảnh {docker.Image}",
            caps
        );
    }

    public ISandbox Create() =>
        new DockerSandbox(
            _docker,
            _options,
            _egress,
            _loggerFactory.CreateLogger<DockerSandbox>(),
            processRunner: _processRunner
        );
}
