using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

/// <summary>
/// Định kỳ dọn dữ liệu quá hạn theo chính sách <c>Retention</c> (plan 018). Nhiều Worker cùng chạy job này nhưng chỉ một
/// tiến trình dọn tại một thời điểm (advisory lock trong <see cref="IRetentionCleaner"/>); các Worker còn lại bỏ qua lượt.
/// Lỗi trong một lượt chỉ được log, không làm dừng host.
/// </summary>
public sealed class RetentionCleanupService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly RetentionOptions _options;
    private readonly ILogger<RetentionCleanupService> _logger;

    public RetentionCleanupService(
        IServiceScopeFactory scopes,
        IOptions<RetentionOptions> options,
        ILogger<RetentionCleanupService> logger
    )
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation(
                "Retention bị tắt (Retention:Enabled=false): không dọn dữ liệu."
            );
            return;
        }

        _logger.LogInformation(
            "Retention bắt đầu: log run {RunLog}d, nội dung request {Request}d, xoá cứng sau {Hard}d (0 = giữ vĩnh viễn), "
                + "artifact {Artifact}d, lô {Batch}, chu kỳ {Interval}{DryRun}",
            _options.RunLogDays,
            _options.CompletedRequestDays,
            _options.HardDeleteDays,
            _options.ArtifactDays,
            _options.BatchSize,
            _options.Interval,
            _options.DryRun ? ", DRY-RUN (không thay đổi dữ liệu)" : string.Empty
        );

        using var timer = new PeriodicTimer(_options.Interval);
        try
        {
            do
            {
                await RunOnceAsync(stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Một lượt dọn. Không ném (trừ khi bị huỷ); trả về null khi lỗi.</summary>
    public async Task<RetentionReport?> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            // Dọn dữ liệu là việc hạ tầng xuyên mọi tenant (như WorkspaceCleanupService/LeaseReaper): phải ở chế độ hệ thống,
            // nếu không filter tenant rỗng khiến không thấy dòng nào (fail-closed) hoặc RLS chặn.
            scope.ServiceProvider.GetService<ITenantContextAccessor>()?.SetSystem();
            var cleaner = scope.ServiceProvider.GetRequiredService<IRetentionCleaner>();
            return await cleaner.RunOnceAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Lượt dọn dữ liệu (Retention) thất bại; sẽ thử lại ở chu kỳ sau.");
            return null;
        }
    }
}
