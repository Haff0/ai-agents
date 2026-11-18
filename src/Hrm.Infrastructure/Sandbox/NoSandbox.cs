using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox;

/// <summary>Môi trường con cho backend chạy thẳng trên host: biến nền của OS + biến được phép chuyển tiếp + biến của policy.</summary>
public static class HostEnvironmentBuilder
{
    public static IReadOnlyDictionary<string, string> Build(
        SandboxSpec spec,
        IReadOnlyDictionary<string, string>? overrides = null
    )
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var env = new Dictionary<string, string>(comparer);

        var names = ConnectAI.Cli.ProcessAiCliRunner.BaselineEnvVars.Concat(
            spec.HostPassThroughEnv ?? Array.Empty<string>()
        );
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value))
            {
                env[name] = value;
            }
        }

        foreach (var variable in spec.Policy.Env)
        {
            env[variable.Name] = variable.Value;
        }

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                env[key] = value;
            }
        }

        return env;
    }
}

/// <summary>
/// KHÔNG cô lập: chạy CLI như process thường trên host (giống plan 001) nhưng vẫn tôn trọng timeout, đầu ra tối đa,
/// môi trường whitelist và giới hạn đĩa. Chỉ dành cho dev; ở production Worker từ chối khởi động.
/// </summary>
public sealed class NoSandbox : ISandbox
{
    private readonly ILogger _logger;
    private readonly TimeSpan _diskCheckInterval;
    private SandboxSpec? _spec;

    public NoSandbox(ILogger logger, TimeSpan diskCheckInterval)
    {
        _logger = logger;
        _diskCheckInterval = diskCheckInterval;
    }

    public string BackendName => SandboxBackendNames.None;

    public Task PrepareAsync(SandboxSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        _spec = spec;
        _logger.LogWarning(
            "SANDBOX TẮT (NoSandbox): CLI của run {RunId} chạy trực tiếp trên host, không cô lập file/mạng/secret. Chỉ dùng cho dev.",
            spec.RunId
        );
        return Task.CompletedTask;
    }

    public Task<SandboxRunResult> RunAsync(SandboxCommand command, CancellationToken ct)
    {
        var spec =
            _spec
            ?? throw new InvalidOperationException("PrepareAsync must be called before RunAsync.");
        var hostSpec = new HostProcessSpec(
            command.Executable,
            command.Args,
            spec.Workspace.WorkDir,
            HostEnvironmentBuilder.Build(spec),
            command.StdinText,
            command.MaxOutputBytes,
            TimeSpan.FromSeconds(spec.Policy.TimeoutSec)
        )
        {
            ObserveOutput = command.ObserveOutput,
        };
        var hooks = new HostProcessHooks
        {
            DiskWatchDirs = new[] { spec.Workspace.WorkDir },
            DiskLimitBytes = spec.Policy.DiskMb * 1024L * 1024L,
            DiskCheckInterval = _diskCheckInterval,
        };
        return HostProcessExecutor.RunAsync(hostSpec, hooks, _logger, ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class NoSandboxBackend : ISandboxBackend
{
    private readonly ILoggerFactory _loggerFactory;
    private readonly IOptionsMonitor<SandboxOptions> _options;

    public NoSandboxBackend(ILoggerFactory loggerFactory, IOptionsMonitor<SandboxOptions> options)
    {
        _loggerFactory = loggerFactory;
        _options = options;
    }

    public string Name => SandboxBackendNames.None;

    public bool IsUnsandboxed => true;

    public string Limitations =>
        "Không cô lập: CLI đọc/ghi mọi file người dùng Worker truy cập được, dùng mạng tự do, không giới hạn CPU/RAM/process. "
        + "Chỉ dùng cho dev; bị từ chối ở production.";

    public Task<SandboxAvailability> CheckAvailabilityAsync(CancellationToken ct) =>
        Task.FromResult(
            new SandboxAvailability(
                true,
                "luôn khả dụng (không cô lập)",
                SandboxCapabilities.DiskLimit | SandboxCapabilities.EnvironmentIsolation
            )
        );

    public ISandbox Create() =>
        new NoSandbox(
            _loggerFactory.CreateLogger<NoSandbox>(),
            TimeSpan.FromSeconds(Math.Max(1, _options.CurrentValue.DiskCheckIntervalSeconds))
        );
}
