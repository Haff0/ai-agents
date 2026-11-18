using Hrm.Infrastructure.Messaging.Inbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Messaging.Outbox;

/// <summary>Vòng lặp nền đọc Outbox theo lô và gửi lên broker; chạy được song song ở nhiều instance (SKIP LOCKED).</summary>
public sealed class OutboxDispatcher : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OutboxDispatcher> _logger;
    private DateTime _lastPurgeUtc = DateTime.MinValue;

    public OutboxDispatcher(
        IServiceScopeFactory scopes,
        OutboxOptions options,
        TimeProvider time,
        ILogger<OutboxDispatcher> logger
    )
    {
        _scopes = scopes;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "OutboxDispatcher bắt đầu: batch={Batch} poll={Poll}.",
            _options.EffectiveBatchSize,
            _options.PollInterval
        );
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = _options.PollInterval;
            try
            {
                var published = await RunOnceAsync(stoppingToken);
                if (published >= _options.EffectiveBatchSize)
                    continue; // còn việc: không nghỉ
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "OutboxDispatcher gặp lỗi; thử lại sau {Delay}.",
                    _options.ErrorDelay
                );
                delay = _options.ErrorDelay;
            }

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Một vòng: gửi một lô, và định kỳ dọn dữ liệu cũ. Tách ra để test gọi trực tiếp.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var published = await scope
            .ServiceProvider.GetRequiredService<OutboxProcessor>()
            .DispatchBatchAsync(ct);

        var now = _time.GetUtcNow().UtcDateTime;
        if (now - _lastPurgeUtc >= _options.PurgeInterval)
        {
            _lastPurgeUtc = now;
            try
            {
                var removed = await scope
                    .ServiceProvider.GetRequiredService<OutboxProcessor>()
                    .PurgeAsync(ct);
                var inbox = await scope
                    .ServiceProvider.GetRequiredService<EfInbox>()
                    .PurgeAsync(_options.Retention, ct);
                if (removed + inbox > 0)
                    _logger.LogInformation(
                        "Đã dọn {Outbox} bản ghi Outbox và {Inbox} bản ghi Inbox quá hạn lưu giữ.",
                        removed,
                        inbox
                    );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Outbox: dọn bản ghi cũ thất bại (sẽ thử lại ở chu kỳ sau)."
                );
            }
        }

        return published;
    }
}
