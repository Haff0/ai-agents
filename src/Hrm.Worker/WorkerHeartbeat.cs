using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker;

/// <summary>Trạng thái sống của Worker, do consumer cập nhật và heartbeat đọc.</summary>
public sealed class WorkerStatus
{
    private long _consuming;
    public bool IsConsuming
    {
        get => Interlocked.Read(ref _consuming) == 1;
        set => Interlocked.Exchange(ref _consuming, value ? 1 : 0);
    }

    private volatile string? _blockedReason;

    /// <summary>
    /// Lý do Worker cố ý KHÔNG nhận job (preflight: thiếu mọi AI CLI, workspace không ghi được). Null = được phép nhận.
    /// Đặt bởi <see cref="CliPreflightService"/> trước khi consumer khởi động.
    /// </summary>
    public string? BlockedReason
    {
        get => _blockedReason;
        set => _blockedReason = value;
    }
}

/// <summary>Ghi log heartbeat định kỳ để giám sát Worker (không mở cổng HTTP).</summary>
public sealed class WorkerHeartbeat : BackgroundService
{
    private readonly WorkerStatus _status;
    private readonly ILogger<WorkerHeartbeat> _logger;
    private readonly TimeSpan _interval;

    public WorkerHeartbeat(
        WorkerStatus status,
        ILogger<WorkerHeartbeat> logger,
        TimeSpan? interval = null
    )
    {
        _status = status;
        _logger = logger;
        _interval = interval ?? TimeSpan.FromSeconds(60);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            do
            {
                if (_status.IsConsuming)
                    _logger.LogInformation("Worker heartbeat: healthy (consuming)");
                else if (_status.BlockedReason is { } blocked)
                    _logger.LogWarning(
                        "Worker heartbeat: unhealthy (not consuming): {Reason}",
                        blocked
                    );
                else
                    _logger.LogWarning("Worker heartbeat: unhealthy (not consuming)");
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }
}
