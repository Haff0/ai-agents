using System.Runtime.Versioning;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox.JobObject;

/// <summary>
/// Backend dự phòng cho Windows không cần Docker: process chạy trực tiếp trên host nhưng nằm trong một Job Object
/// (giới hạn RAM/process/CPU, diệt cả cây khi huỷ/timeout/Worker sập), môi trường được lọc, TEMP riêng cho từng run và
/// đo dung lượng ghi. KHÔNG cô lập file hay mạng (xem <see cref="JobObjectSandboxBackend.Limitations"/>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class JobObjectSandbox : ISandbox
{
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly ILogger _logger;
    private WindowsJob? _job;
    private SandboxSpec? _spec;
    private string? _tempDir;

    public JobObjectSandbox(IOptionsMonitor<SandboxOptions> options, ILogger logger)
    {
        _options = options;
        _logger = logger;
    }

    public string BackendName => SandboxBackendNames.JobObject;

    /// <summary>PID các process đang ở trong job (rỗng sau khi dispose). Dùng cho chẩn đoán/test.</summary>
    public IReadOnlyList<int> ActiveProcessIds() => _job?.ProcessIds() ?? Array.Empty<int>();

    /// <summary>Số liệu của job ở lần chạy gần nhất (dùng cho chẩn đoán/test).</summary>
    public WindowsJobStats? LastStats { get; private set; }

    public Task PrepareAsync(SandboxSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Policy.Validate();
        _spec = spec;

        var scratchRoot = Path.GetFullPath(_options.CurrentValue.ScratchRoot);
        _tempDir = Path.Combine(scratchRoot, "tmp-" + spec.RunId);
        Directory.CreateDirectory(_tempDir);

        _job = new WindowsJob();
        _job.Configure(spec.Policy.MemoryMb, spec.Policy.MaxProcesses, spec.Policy.Cpu);
        return Task.CompletedTask;
    }

    public async Task<SandboxRunResult> RunAsync(SandboxCommand command, CancellationToken ct)
    {
        var spec =
            _spec
            ?? throw new InvalidOperationException("PrepareAsync must be called before RunAsync.");
        var job = _job!;

        var result = await HostProcessExecutor
            .RunAsync(BuildHostSpec(spec, command), BuildHooks(spec, job), _logger, ct)
            .ConfigureAwait(false);
        job.Terminate();

        // Windows không báo "OOM-killed": cấp phát vượt giới hạn job chỉ thất bại. Suy luận từ đỉnh bộ nhớ chạm trần.
        if (
            result.ExitCode != 0
            && !result.TimedOut
            && LastStats is { } stats
            && job.JobMemoryLimitBytes > 0
            && stats.PeakJobMemoryBytes >= job.JobMemoryLimitBytes * 9 / 10
        )
        {
            result = result with { OutOfMemory = true };
        }

        return result;
    }

    private HostProcessSpec BuildHostSpec(SandboxSpec spec, SandboxCommand command)
    {
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TEMP"] = _tempDir!,
            ["TMP"] = _tempDir!,
        };

        return new HostProcessSpec(
            command.Executable,
            command.Args,
            spec.Workspace.WorkDir,
            HostEnvironmentBuilder.Build(spec, overrides),
            command.StdinText,
            command.MaxOutputBytes,
            TimeSpan.FromSeconds(spec.Policy.TimeoutSec)
        )
        {
            ObserveOutput = command.ObserveOutput,
        };
    }

    private HostProcessHooks BuildHooks(SandboxSpec spec, WindowsJob job) =>
        new()
        {
            // Gán vào job ngay sau khi khởi động; lỗi ⇒ diệt process, không bao giờ chạy ngoài giới hạn.
            OnStarted = process => job.Assign(process),
            OnAbort = () =>
            {
                CaptureStats(job);
                job.Terminate();
                return Task.CompletedTask;
            },
            // Process chính thoát: chụp số liệu rồi diệt cả những process mồ côi còn sót (chúng giữ pipe và sống ngoài tầm kiểm soát).
            OnExited = () =>
            {
                CaptureStats(job);
                job.Terminate();
                return Task.CompletedTask;
            },
            DiskWatchDirs = new[] { spec.Workspace.WorkDir, _tempDir! },
            DiskLimitBytes = spec.Policy.DiskMb * 1024L * 1024L,
            DiskCheckInterval = TimeSpan.FromSeconds(
                Math.Max(1, _options.CurrentValue.DiskCheckIntervalSeconds)
            ),
        };

    private void CaptureStats(WindowsJob job)
    {
        try
        {
            LastStats = job.Stats();
        }
        catch (Exception ex)
            when (ex
                    is System.ComponentModel.Win32Exception
                        or InvalidOperationException
                        or ObjectDisposedException
            )
        {
            _logger.LogDebug(ex, "Không đọc được số liệu job");
        }
    }

    public ValueTask DisposeAsync()
    {
        _job?.Dispose();
        _job = null;
        if (_tempDir is not null)
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(
                    ex,
                    "Không xoá được thư mục TEMP của sandbox {Dir}; reaper sẽ dọn",
                    _tempDir
                );
            }
        }

        return ValueTask.CompletedTask;
    }
}

public sealed class JobObjectSandboxBackend : ISandboxBackend
{
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly ILoggerFactory _loggerFactory;

    public JobObjectSandboxBackend(
        IOptionsMonitor<SandboxOptions> options,
        ILoggerFactory loggerFactory
    )
    {
        _options = options;
        _loggerFactory = loggerFactory;
    }

    public string Name => SandboxBackendNames.JobObject;

    public bool IsUnsandboxed => false;

    public string Limitations =>
        "Windows Job Object chỉ giới hạn tài nguyên và dọn cây process: KHÔNG chặn đọc/ghi file ngoài workspace, KHÔNG chặn mạng "
        + "(allowlist chỉ có ở Docker). RAM tính theo bộ nhớ commit của cả job; process con có thể chạy vài ms trước khi được gán vào job. "
        + "Dùng Docker (hoặc WSL2 + bubblewrap) cho production.";

    public Task<SandboxAvailability> CheckAvailabilityAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(SandboxAvailability.Unavailable("chỉ chạy trên Windows"));
        }

        try
        {
            using var probe = new WindowsJob();
            probe.Configure(memoryMb: 64, maxProcesses: 8, cpu: 1);
        }
        catch (Exception ex)
            when (ex is System.ComponentModel.Win32Exception or DllNotFoundException)
        {
            return Task.FromResult(
                SandboxAvailability.Unavailable($"không tạo được Job Object: {ex.Message}")
            );
        }

        var caps =
            SandboxCapabilities.EnvironmentIsolation
            | SandboxCapabilities.ProcessLimit
            | SandboxCapabilities.MemoryLimit
            | SandboxCapabilities.CpuLimit
            | SandboxCapabilities.DiskLimit
            | SandboxCapabilities.KillTreeOnDispose;
        return Task.FromResult(new SandboxAvailability(true, "Windows Job Object", caps));
    }

    public ISandbox Create()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("JobObject sandbox chỉ chạy trên Windows.");
        }

        return new JobObjectSandbox(_options, _loggerFactory.CreateLogger<JobObjectSandbox>());
    }
}
