using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Tests.Workspace;
using Hrm.Worker;
using Hrm.Worker.Consumers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.WorkerRuntime;

/// <summary>Plan 017: thiếu hết CLI / workspace không ghi được thì Worker không nhận job và log lỗi rõ ràng.</summary>
public class CliPreflightServiceTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class TestOptionsMonitor : IOptionsMonitor<AiCliOptions>
    {
        public TestOptionsMonitor(AiCliOptions value) => CurrentValue = value;

        public AiCliOptions CurrentValue { get; }

        public AiCliOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<AiCliOptions, string?> listener) => null;
    }

    private static AiCliProviderOptions Present() => new() { Executable = "dotnet" }; // `dotnet --version` thật

    private static AiCliProviderOptions Missing() =>
        new() { Executable = "hrm-no-such-cli-" + Guid.NewGuid().ToString("N") };

    private (
        CliPreflightService Service,
        CliAvailabilityRegistry Registry,
        WorkerStatus Status,
        ListLogger<CliPreflightService> Log
    ) Create(
        AiCliProviderOptions claude,
        AiCliProviderOptions codex,
        AiCliProviderOptions gemini,
        string? workspaceRoot = null
    )
    {
        var options = new AiCliOptions { PreflightTimeoutSeconds = 30 };
        options.Providers["claude"] = claude;
        options.Providers["codex"] = codex;
        options.Providers["gemini"] = gemini;
        var preflight = new CliPreflight(
            new TestOptionsMonitor(options),
            new IAiCliAdapter[]
            {
                new ClaudeCliAdapter(),
                new CodexCliAdapter(),
                new GeminiCliAdapter(),
            }
        );
        var registry = new CliAvailabilityRegistry();
        var status = new WorkerStatus();
        var log = new ListLogger<CliPreflightService>();
        var workspace = Options.Create(
            new WorkspaceOptions { RootPath = workspaceRoot ?? _tmp.Sub("ws") }
        );
        return (
            new CliPreflightService(preflight, registry, workspace, status, log),
            registry,
            status,
            log
        );
    }

    [Fact]
    public async Task AllCliMissing_BlocksWorker_AndLogsClearError()
    {
        var (service, registry, status, log) = Create(Missing(), Missing(), Missing());

        await service.StartAsync(CancellationToken.None);

        Assert.False(registry.AnyAvailable);
        Assert.NotNull(status.BlockedReason);
        Assert.Contains("Không có AI CLI nào khả dụng", status.BlockedReason);
        Assert.Equal(
            3,
            log.Entries.Count(e =>
                e.Level == LogLevel.Warning && e.Message.Contains("KHÔNG khả dụng")
            )
        );
        Assert.Contains(
            log.Entries,
            e => e.Level == LogLevel.Error && e.Message.Contains("KHÔNG nhận job")
        );
    }

    [Fact]
    public async Task SomeCliMissing_WorkerStillAccepts_MissingOnesExcluded()
    {
        var (service, registry, status, log) = Create(Present(), Missing(), Missing());

        await service.StartAsync(CancellationToken.None);

        Assert.Null(status.BlockedReason);
        Assert.True(registry.IsAvailable("claude"));
        Assert.False(registry.IsAvailable("codex"));
        Assert.False(registry.IsAvailable("gemini"));
        Assert.Contains(
            log.Entries,
            e =>
                e.Level == LogLevel.Information
                && e.Message.Contains("claude")
                && e.Message.Contains("khả dụng:")
        );
        Assert.DoesNotContain(log.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task AllCliPresent_NoWarnings()
    {
        var (service, registry, status, log) = Create(Present(), Present(), Present());

        await service.StartAsync(CancellationToken.None);

        Assert.Null(status.BlockedReason);
        Assert.True(
            registry.IsAvailable("claude")
                && registry.IsAvailable("codex")
                && registry.IsAvailable("gemini")
        );
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task WorkspaceNotWritable_BlocksWorkerEvenWhenCliPresent()
    {
        var file = _tmp.Sub("not-a-dir");
        File.WriteAllText(file, "x");
        var (service, _, status, _) = Create(
            Present(),
            Present(),
            Present(),
            workspaceRoot: Path.Combine(file, "workspaces")
        );

        await service.StartAsync(CancellationToken.None);

        Assert.NotNull(status.BlockedReason);
        Assert.Contains("không ghi được", status.BlockedReason);
    }

    // ---- Consumer: bị chặn thì không kết nối Rabbit, không nhận job ----

    [Fact]
    public async Task Consumer_WhenBlocked_ReturnsWithoutConnectingOrConsuming()
    {
        var status = new WorkerStatus { BlockedReason = "Không có AI CLI nào khả dụng (test)." };
        var log = new ListLogger<RabbitEventConsumer>();
        // Nếu consumer cố kết nối, factory này sẽ ném vì Rabbit:Host không tồn tại; scopeFactory/processor không bao giờ được dùng.
        var rabbit = new Hrm.Infrastructure.Messaging.RabbitOptions
        {
            Host = "hrm-no-such-rabbit.invalid",
        };
        using var consumer = new RabbitEventConsumer(
            log,
            rabbit,
            new WorkerOptions(),
            new RabbitConnectionFactory(),
            null!,
            null!,
            status
        );

        await consumer.StartAsync(CancellationToken.None);
        await consumer.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(status.IsConsuming);
        Assert.Contains(
            log.Entries,
            e =>
                e.Level == LogLevel.Error
                && e.Message.Contains("KHÔNG nhận job")
                && e.Message.Contains("AI CLI")
        );
    }

    [Fact]
    public async Task Heartbeat_ReportsBlockedReason()
    {
        var status = new WorkerStatus { BlockedReason = "thiếu CLI" };
        var log = new ListLogger<WorkerHeartbeat>();
        using var heartbeat = new WorkerHeartbeat(status, log, TimeSpan.FromHours(1));

        await heartbeat.StartAsync(CancellationToken.None);
        await Task.Delay(200);
        await heartbeat.StopAsync(CancellationToken.None);

        Assert.Contains(
            log.Entries,
            e =>
                e.Level == LogLevel.Warning
                && e.Message.Contains("unhealthy")
                && e.Message.Contains("thiếu CLI")
        );
    }
}
