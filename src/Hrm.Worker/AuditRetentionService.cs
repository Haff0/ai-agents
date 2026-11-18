using Hrm.Application.Abstractions.Audit;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker;

/// <summary>
/// Định kỳ dọn audit quá hạn giữ (plan 025 phase 4). Thời hạn giữ <c>Audit:RetentionDays</c> (mặc định 365 ngày) tách khỏi
/// dữ liệu run nên các job dọn khác không bao giờ đụng tới audit. <c>RetentionDays &lt;= 0</c> = giữ vô hạn, job không chạy.
/// Nhiều Worker cùng chạy vẫn an toàn (DELETE theo tuổi là idempotent). Lỗi một lượt chỉ được log.
/// </summary>
public sealed class AuditRetentionService : BackgroundService
{
    private readonly IAuditRetention _retention;
    private readonly AuditOptions _options;
    private readonly ILogger<AuditRetentionService> _logger;

    public AuditRetentionService(
        IAuditRetention retention,
        AuditOptions options,
        ILogger<AuditRetentionService> logger
    )
    {
        _retention = retention;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.Retention is not { } retention)
        {
            _logger.LogInformation(
                "Dọn audit bị tắt (Audit:RetentionDays={Days}): giữ vô hạn.",
                _options.RetentionDays
            );
            return;
        }

        _logger.LogInformation(
            "Dọn audit: giữ {Days} ngày, quét mỗi {Interval}.",
            retention.TotalDays,
            _options.PurgeInterval
        );

        using var timer = new PeriodicTimer(_options.PurgeInterval);
        try
        {
            do
            {
                await PurgeOnceAsync(stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Một lượt dọn. Không ném (trừ khi bị huỷ); trả 0 khi lỗi. Tách ra để test gọi trực tiếp.</summary>
    public async Task<int> PurgeOnceAsync(CancellationToken ct)
    {
        try
        {
            return await _retention.PurgeExpiredAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Dọn audit thất bại; sẽ thử lại ở chu kỳ sau.");
            return 0;
        }
    }
}
