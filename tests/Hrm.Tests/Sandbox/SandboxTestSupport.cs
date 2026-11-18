using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Sandbox;

public sealed class StaticOptionsMonitor<T> : IOptionsMonitor<T>
{
    public StaticOptionsMonitor(T value) => CurrentValue = value;

    public T CurrentValue { get; }

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

/// <summary>Logger gom mọi dòng log để test khẳng định "không lộ giá trị secret".</summary>
public sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Lines { get; } = new();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        lock (Lines)
        {
            Lines.Add(
                $"{logLevel}: {formatter(state, exception)}"
                    + (exception is null ? string.Empty : " | " + exception)
            );
        }
    }

    public string All
    {
        get
        {
            lock (Lines)
            {
                return string.Join("\n", Lines);
            }
        }
    }
}

public sealed class FakeSandbox : ISandbox
{
    private readonly Func<
        SandboxSpec,
        SandboxCommand,
        CancellationToken,
        Task<SandboxRunResult>
    > _run;

    public FakeSandbox(
        string backendName,
        Func<SandboxSpec, SandboxCommand, CancellationToken, Task<SandboxRunResult>>? run = null
    )
    {
        BackendName = backendName;
        _run =
            run
            ?? (
                (_, _, _) =>
                    Task.FromResult(
                        new SandboxRunResult(
                            0,
                            "ok",
                            string.Empty,
                            false,
                            TimeSpan.FromMilliseconds(5),
                            false
                        )
                    )
            );
    }

    public string BackendName { get; }

    public SandboxSpec? Spec { get; private set; }

    public SandboxCommand? Command { get; private set; }

    public bool Disposed { get; private set; }

    public Exception? PrepareFailure { get; set; }

    public Task PrepareAsync(SandboxSpec spec, CancellationToken ct)
    {
        Spec = spec;
        if (PrepareFailure is not null)
        {
            throw PrepareFailure;
        }

        return Task.CompletedTask;
    }

    public Task<SandboxRunResult> RunAsync(SandboxCommand command, CancellationToken ct)
    {
        Command = command;
        return _run(Spec!, command, ct);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

public sealed class FakeBackend : ISandboxBackend
{
    private readonly Func<FakeSandbox>? _factory;

    public FakeBackend(
        string name,
        bool available = true,
        bool unsandboxed = false,
        SandboxCapabilities capabilities = SandboxCapabilities.None,
        Func<FakeSandbox>? factory = null
    )
    {
        Name = name;
        IsUnsandboxed = unsandboxed;
        Availability = available
            ? new SandboxAvailability(true, "fake ok", capabilities)
            : SandboxAvailability.Unavailable("fake unavailable");
        _factory = factory;
    }

    public string Name { get; }

    public bool IsUnsandboxed { get; }

    public string Limitations => "fake limitations";

    public SandboxAvailability Availability { get; set; }

    public int CheckCount { get; private set; }

    public List<FakeSandbox> Created { get; } = new();

    public Task<SandboxAvailability> CheckAvailabilityAsync(CancellationToken ct)
    {
        CheckCount++;
        return Task.FromResult(Availability);
    }

    public ISandbox Create()
    {
        var sandbox = _factory?.Invoke() ?? new FakeSandbox(Name);
        Created.Add(sandbox);
        return sandbox;
    }
}

public static class ShellSnippets
{
    /// <summary>
    /// Cố sinh <paramref name="attempts"/> process nền rồi đếm số process trong pid namespace. Đếm bằng glob của shell (builtin):
    /// khi đã chạm giới hạn pids, shell KHÔNG fork được `ls`/`grep` nữa — bản đếm bằng `ls /proc | grep -c` trả về chuỗi rỗng
    /// ở CI Docker/bwrap thật nên chính test sai chứ không phải sandbox.
    /// </summary>
    public static string ForkStormThenCountPids(int attempts) =>
        $"echo FORK_STORM_STARTED; i=0; while [ $i -lt {attempts} ]; do sleep 30 & i=$((i+1)); done; "
        + "n=0; for d in /proc/[0-9]*; do n=$((n+1)); done; echo PID_COUNT=$n";

    /// <summary>
    /// Khi đạt giới hạn pids của cgroup, shell có thể bị chấm dứt trước lệnh đếm cuối.
    /// Trong trường hợp đó, một exit code khác 0 sau marker khởi động cũng chứng minh
    /// phép thử đã chạy và không treo. Không chấp nhận việc không chạy được sandbox.
    /// </summary>
    public static void AssertForkStormContained(
        string stdout,
        int exitCode,
        bool timedOut,
        int maxProcesses
    )
    {
        Assert.False(timedOut, "Fork storm was not contained before the run timeout.");
        Assert.Contains("FORK_STORM_STARTED", stdout);
        var countLine = stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .LastOrDefault(line => line.StartsWith("PID_COUNT=", StringComparison.Ordinal));
        if (countLine is not null && int.TryParse(countLine["PID_COUNT=".Length..], out var count))
        {
            Assert.InRange(count, 1, maxProcesses);
        }
        else
        {
            // Shell terminated while exhausted by the process cap. A clean exit without
            // a count is not evidence of isolation, so it must fail.
            Assert.NotEqual(0, exitCode);
        }
    }
}

public static class SandboxTestHelpers
{
    public static SandboxBackendSelector Selector(
        SandboxOptions options,
        string environment,
        params ISandboxBackend[] backends
    ) =>
        new(
            backends,
            new StaticOptionsMonitor<SandboxOptions>(options),
            new SandboxEnvironment(environment),
            new ListLogger<SandboxBackendSelector>()
        );
}
