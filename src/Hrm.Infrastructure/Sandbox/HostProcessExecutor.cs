using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Sandbox;

/// <summary>Đo dung lượng thư mục để ép <see cref="SandboxPolicy.DiskMb"/> ở backend không có quota sẵn.</summary>
public static class DiskQuotaWatcher
{
    /// <summary>Tổng kích thước file (bỏ qua symlink/junction). Dừng sớm khi vượt <paramref name="stopAfterBytes"/>.</summary>
    public static long MeasureBytes(
        IEnumerable<string> directories,
        long stopAfterBytes = long.MaxValue
    )
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        long total = 0;
        foreach (var dir in directories)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            try
            {
                foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*", options))
                {
                    try
                    {
                        total += file.Length;
                    }
                    catch (IOException)
                    {
                        // file biến mất giữa lúc duyệt
                    }

                    if (total > stopAfterBytes)
                    {
                        return total;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Thư mục bị xoá/đổi quyền khi đang đo: bỏ qua lần đo này.
            }
        }

        return total;
    }

    /// <summary>Hoàn tất với true khi vượt hạn mức; với false khi bị huỷ (run kết thúc).</summary>
    public static async Task<bool> WatchAsync(
        IReadOnlyList<string> directories,
        long limitBytes,
        TimeSpan interval,
        CancellationToken ct
    )
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(interval, ct).ConfigureAwait(false);
                if (MeasureBytes(directories, limitBytes) > limitBytes)
                {
                    return true;
                }
            }
        }
        catch (OperationCanceledException) { }

        return false;
    }
}

/// <summary>Một process chạy trực tiếp trên host (dùng cho NoSandbox, JobObject, Bubblewrap và cả lệnh <c>docker run</c>).</summary>
public sealed record HostProcessSpec(
    string FileName,
    IReadOnlyList<string> Args,
    string WorkDir,
    IReadOnlyDictionary<string, string> Env,
    string? StdinText,
    int MaxOutputBytes,
    TimeSpan Timeout
)
{
    public Action<string, string>? ObserveOutput { get; init; }
}

public sealed class HostProcessHooks
{
    /// <summary>Gọi ngay sau khi process khởi động (ví dụ gán vào Job Object). Ném lỗi ⇒ process bị diệt và run thất bại.</summary>
    public Action<Process>? OnStarted { get; init; }

    /// <summary>Gọi khi run bị huỷ/timeout/quá đĩa, ngoài việc diệt cây process (ví dụ <c>docker rm -f</c>). Không được ném lỗi ra ngoài.</summary>
    public Func<Task>? OnAbort { get; init; }

    /// <summary>Gọi ngay khi process chính thoát (trước khi chờ pipe đóng): dọn process con mồ côi, ví dụ diệt cả Job Object.</summary>
    public Func<Task>? OnExited { get; init; }

    /// <summary>Thư mục cần đo dung lượng; rỗng ⇒ không đo.</summary>
    public IReadOnlyList<string> DiskWatchDirs { get; init; } = Array.Empty<string>();

    public long DiskLimitBytes { get; init; } = long.MaxValue;

    public TimeSpan DiskCheckInterval { get; init; } = TimeSpan.FromSeconds(3);
}

/// <summary>
/// Chạy một process con: argv qua ArgumentList (không shell), môi trường dựng sẵn (xoá sạch rồi đặt lại),
/// đầu ra bị chặn trần, timeout cứng, diệt cả cây process, và tuỳ chọn đo dung lượng ghi.
/// </summary>
public static class HostProcessExecutor
{
    private static readonly TimeSpan DrainGracePeriod = TimeSpan.FromSeconds(5);

    public static async Task<SandboxRunResult> RunAsync(
        HostProcessSpec spec,
        HostProcessHooks hooks,
        ILogger logger,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(hooks);
        ct.ThrowIfCancellationRequested();

        using var process = new Process { StartInfo = BuildStartInfo(spec) };
        var stopwatch = Stopwatch.StartNew();
        StartProcess(process, spec, hooks, logger);

        using var run = new ProcessRun(process, spec, hooks, logger, ct);
        var timedOut = await run.WaitAsync().ConfigureAwait(false);
        await run.FinishAsync().ConfigureAwait(false);
        stopwatch.Stop();
        return run.ToResult(timedOut, stopwatch.Elapsed);
    }

    private static ProcessStartInfo BuildStartInfo(HostProcessSpec spec)
    {
        var psi = new ProcessStartInfo
        {
            FileName = spec.FileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (!string.IsNullOrWhiteSpace(spec.WorkDir))
        {
            psi.WorkingDirectory = spec.WorkDir;
        }

        foreach (var arg in spec.Args)
        {
            psi.ArgumentList.Add(arg);
        }

        psi.Environment.Clear();
        foreach (var (key, value) in spec.Env)
        {
            psi.Environment[key] = value;
        }
        return psi;
    }

    private static void StartProcess(
        Process process,
        HostProcessSpec spec,
        HostProcessHooks hooks,
        ILogger logger
    )
    {
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Failed to start '{spec.FileName}': {ex.Message}",
                ex
            );
        }

        try
        {
            hooks.OnStarted?.Invoke(process);
        }
        catch
        {
            KillTree(process, logger);
            throw;
        }
    }

    /// <summary>Một lần chạy process đã khởi động: đọc đầu ra có trần, timeout, đo đĩa và hậu quả khi huỷ.</summary>
    private sealed class ProcessRun : IDisposable
    {
        private readonly Process _process;
        private readonly HostProcessSpec _spec;
        private readonly HostProcessHooks _hooks;
        private readonly ILogger _logger;
        private readonly CancellationToken _ct;
        private readonly Task<BoundedOutput> _stdoutTask;
        private readonly Task<BoundedOutput> _stderrTask;
        private readonly Task _stdinTask;
        private readonly CancellationTokenSource _timeoutCts;
        private readonly CancellationTokenSource _limitCts = new();
        private readonly CancellationTokenSource _linkedCts;
        private readonly CancellationTokenSource _watchCts = new();
        private Task? _watchTask;
        private bool _diskExceeded;

        public ProcessRun(
            Process process,
            HostProcessSpec spec,
            HostProcessHooks hooks,
            ILogger logger,
            CancellationToken ct
        )
        {
            _process = process;
            _spec = spec;
            _hooks = hooks;
            _logger = logger;
            _ct = ct;
            _stdoutTask = ReadBoundedAsync(
                process.StandardOutput.BaseStream,
                spec.MaxOutputBytes,
                "stdout",
                spec.ObserveOutput
            );
            _stderrTask = ReadBoundedAsync(
                process.StandardError.BaseStream,
                spec.MaxOutputBytes,
                "stderr",
                spec.ObserveOutput
            );
            _stdinTask = WriteStdinAsync(process, spec.StdinText);

            _timeoutCts = new CancellationTokenSource(spec.Timeout);
            _linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                ct,
                _timeoutCts.Token,
                _limitCts.Token
            );
            StartDiskWatcher();
        }

        private void StartDiskWatcher()
        {
            if (_hooks.DiskWatchDirs.Count == 0 || _hooks.DiskLimitBytes >= long.MaxValue)
                return;
            _watchTask = Task.Run(async () =>
            {
                if (
                    await DiskQuotaWatcher
                        .WatchAsync(
                            _hooks.DiskWatchDirs,
                            _hooks.DiskLimitBytes,
                            _hooks.DiskCheckInterval,
                            _watchCts.Token
                        )
                        .ConfigureAwait(false)
                )
                {
                    _diskExceeded = true;
                    _limitCts.Cancel();
                }
            });
        }

        /// <summary>Chờ process thoát; true khi bị diệt vì timeout. Huỷ từ ngoài thì dọn rồi ném lại.</summary>
        public async Task<bool> WaitAsync()
        {
            try
            {
                await _process.WaitForExitAsync(_linkedCts.Token).ConfigureAwait(false);

                // Process chính đã thoát: dọn hậu duệ còn sót (nếu backend làm được) rồi chỉ chờ pipe đóng trong thời gian ngắn,
                // để cháu mồ côi giữ pipe không kéo run kéo dài tới tận timeout.
                await NotifyExitedAsync(_hooks, _logger).ConfigureAwait(false);
                await DrainPipesBrieflyAsync().ConfigureAwait(false);
                return false;
            }
            catch (OperationCanceledException) when (_linkedCts.IsCancellationRequested)
            {
                KillTree(_process, _logger);
                await AbortAsync(_hooks, _logger).ConfigureAwait(false);
                if (_ct.IsCancellationRequested)
                {
                    await FinishAsync().ConfigureAwait(false);
                    _ct.ThrowIfCancellationRequested();
                }

                return !_diskExceeded;
            }
        }

        private async Task DrainPipesBrieflyAsync()
        {
            try
            {
                await Task.WhenAll(_stdoutTask, _stderrTask)
                    .WaitAsync(DrainGracePeriod, _linkedCts.Token)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _logger.LogWarning(
                    "Process '{File}' đã thoát nhưng pipe đầu ra còn bị giữ bởi process con mồ côi; trả phần đầu ra đã nhận",
                    _spec.FileName
                );
            }
        }

        public async Task FinishAsync()
        {
            await DrainAsync(_stdoutTask, _stderrTask, _stdinTask).ConfigureAwait(false);
            await StopWatcherAsync(_watchCts, _watchTask).ConfigureAwait(false);
        }

        public SandboxRunResult ToResult(bool timedOut, TimeSpan elapsed)
        {
            var stdout = _stdoutTask.IsCompletedSuccessfully
                ? _stdoutTask.Result
                : BoundedOutput.Empty;
            var stderr = _stderrTask.IsCompletedSuccessfully
                ? _stderrTask.Result
                : BoundedOutput.Empty;
            var killed = timedOut || _diskExceeded;
            var exitCode = killed || !_process.HasExited ? -1 : _process.ExitCode;

            return new SandboxRunResult(
                exitCode,
                stdout.Text,
                stderr.Text,
                timedOut,
                elapsed,
                stdout.Truncated || stderr.Truncated,
                OutOfMemory: false,
                DiskLimitExceeded: _diskExceeded
            );
        }

        public void Dispose()
        {
            _watchCts.Dispose();
            _linkedCts.Dispose();
            _limitCts.Dispose();
            _timeoutCts.Dispose();
        }
    }

    private static async Task StopWatcherAsync(CancellationTokenSource watchCts, Task? watchTask)
    {
        if (watchTask is null)
        {
            return;
        }

        await watchCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await watchTask.WaitAsync(DrainGracePeriod).ConfigureAwait(false);
        }
        catch
        {
            // watcher chỉ phục vụ; lỗi của nó không được làm hỏng kết quả run
        }
    }

    private static async Task NotifyExitedAsync(HostProcessHooks hooks, ILogger logger)
    {
        if (hooks.OnExited is null)
        {
            return;
        }

        try
        {
            await hooks.OnExited().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Sandbox exit hook failed");
        }
    }

    private static async Task AbortAsync(HostProcessHooks hooks, ILogger logger)
    {
        if (hooks.OnAbort is null)
        {
            return;
        }

        try
        {
            await hooks.OnAbort().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Sandbox abort hook failed");
        }
    }

    private static async Task WriteStdinAsync(Process process, string? text)
    {
        try
        {
            if (!string.IsNullOrEmpty(text))
            {
                var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
                await process.StandardInput.BaseStream.WriteAsync(bytes).ConfigureAwait(false);
                await process.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
            when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Process thoát/đóng stdin trước khi đọc hết prompt: mã thoát sẽ nói lên kết quả.
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (Exception ex) when (IsStdinCloseFailure(ex)) { }
        }
    }

    /// <summary>Đóng stdin của tiến trình đã thoát/đã dispose: bỏ qua, không phải lỗi.</summary>
    private static bool IsStdinCloseFailure(Exception ex) =>
        ex is IOException or ObjectDisposedException or InvalidOperationException;

    private static async Task<BoundedOutput> ReadBoundedAsync(
        Stream stream,
        int maxBytes,
        string kind,
        Action<string, string>? observer
    )
    {
        maxBytes = Math.Max(0, maxBytes);
        var kept = new MemoryStream();
        var buffer = new byte[16 * 1024];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            total += read;
            var room = maxBytes - (int)kept.Length;
            if (room > 0)
            {
                kept.Write(buffer, 0, Math.Min(room, read));
            }

            // Vẫn đọc tiếp để process con không bị nghẽn pipe.
        }

        var captured = Encoding.UTF8.GetString(kept.GetBuffer(), 0, (int)kept.Length);
        Hrm.Application.Abstractions.Diagnostics.RunOutputObservation.Notify(
            observer,
            kind,
            captured,
            total > maxBytes
        );
        return new BoundedOutput(captured, total > maxBytes);
    }

    private static async Task DrainAsync(params Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks).WaitAsync(DrainGracePeriod).ConfigureAwait(false);
        }
        catch
        {
            // Pipe bị cháu giữ, hoặc lỗi đọc: trả những gì đã có.
        }
    }

    private static void KillTree(Process process, ILogger logger)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            logger.LogWarning(ex, "Failed to kill sandboxed process tree");
        }
    }

    private sealed record BoundedOutput(string Text, bool Truncated)
    {
        public static readonly BoundedOutput Empty = new(string.Empty, false);
    }
}

/// <summary>Seam để test luồng điều khiển của backend mà không cần chạy process thật.</summary>
public interface IHostProcessRunner
{
    Task<SandboxRunResult> RunAsync(
        HostProcessSpec spec,
        HostProcessHooks hooks,
        ILogger logger,
        CancellationToken ct
    );
}

public sealed class DefaultHostProcessRunner : IHostProcessRunner
{
    public static readonly DefaultHostProcessRunner Instance = new();

    public Task<SandboxRunResult> RunAsync(
        HostProcessSpec spec,
        HostProcessHooks hooks,
        ILogger logger,
        CancellationToken ct
    ) => HostProcessExecutor.RunAsync(spec, hooks, logger, ct);
}
