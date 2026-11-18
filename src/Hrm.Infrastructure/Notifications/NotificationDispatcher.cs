using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Notifications;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Notifications;

/// <summary>
/// Vòng lặp nền gửi thông báo (plan 020). Chạy trong Worker (xem <c>AddNotificationDispatcher</c>); nhiều Worker/luồng
/// chạy song song vẫn an toàn nhờ nhận hàng bằng cập nhật có điều kiện. Mỗi lần xử lý một hàng trong scope và ngữ cảnh
/// hệ thống riêng, nên lỗi của một receiver không chặn hay làm hỏng các hàng khác.
/// </summary>
public sealed class NotificationDispatcher : BackgroundService
{
    private static readonly TimeSpan ErrorDelay = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory _scopes;
    private readonly NotificationOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<NotificationDispatcher> _logger;
    private DateTime _lastPurgeUtc = DateTime.MinValue;

    public NotificationDispatcher(
        IServiceScopeFactory scopes,
        NotificationOptions options,
        TimeProvider time,
        ILogger<NotificationDispatcher> logger
    )
    {
        _scopes = scopes;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.DispatcherEnabled)
        {
            _logger.LogInformation(
                "NotificationDispatcher đã tắt (Notifications:DispatcherEnabled=false)."
            );
            return;
        }

        if (string.IsNullOrWhiteSpace(_options.SecretKey))
            _logger.LogWarning(
                "Notifications:SecretKey chưa cấu hình: không đăng ký được subscription mới và thông báo đang chờ sẽ không gửi được."
            );

        _logger.LogInformation(
            "NotificationDispatcher bắt đầu: {Workers} luồng, timeout {Timeout}, tối đa {Max} lần thử.",
            _options.EffectiveConcurrency,
            _options.RequestTimeout,
            _options.EffectiveMaxAttempts
        );

        var workers = Enumerable
            .Range(0, _options.EffectiveConcurrency)
            .Select(i => RunWorkerAsync(i == 0, stoppingToken))
            .ToArray();
        try
        {
            await Task.WhenAll(workers);
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunWorkerAsync(bool purges, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = _options.PollInterval;
            try
            {
                if (purges)
                    await PurgeIfDueAsync(stoppingToken);
                if (await RunOnceAsync(stoppingToken))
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
                    "NotificationDispatcher gặp lỗi; thử lại sau {Delay}.",
                    ErrorDelay
                );
                delay = ErrorDelay;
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

    /// <summary>Xử lý tối đa một hàng. Tách ra để test gọi trực tiếp. Trả true nếu đã xử lý một hàng.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        // Thông báo là việc của hạ tầng, xuyên mọi tenant: context tenant rỗng là fail-closed nên phải đặt chế độ hệ thống.
        scope.ServiceProvider.GetService<ITenantContextAccessor>()?.SetSystem();
        var processor = scope.ServiceProvider.GetRequiredService<NotificationProcessor>();
        return await processor.ProcessNextAsync(ct) is not null;
    }

    private async Task PurgeIfDueAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        if (now - _lastPurgeUtc < _options.PurgeInterval)
            return;
        _lastPurgeUtc = now;

        try
        {
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetService<ITenantContextAccessor>()?.SetSystem();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var removed = await PurgeAsync(db, now - _options.Retention, ct);
            if (removed > 0)
                _logger.LogInformation(
                    "Đã dọn {Count} bản ghi thông báo quá hạn lưu giữ.",
                    removed
                );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Dọn bản ghi thông báo cũ thất bại (sẽ thử lại ở chu kỳ sau).");
        }
    }

    /// <summary>Xoá hàng đã ở trạng thái cuối trước mốc <paramref name="cutoffUtc"/>; hàng còn Pending không bao giờ bị xoá.</summary>
    public static async Task<int> PurgeAsync(
        AppDbContext db,
        DateTime cutoffUtc,
        CancellationToken ct
    )
    {
        var old = db.NotificationDeliveries.Where(d =>
            d.Status != NotificationDeliveryStatus.Pending
            && d.CompletedUtc != null
            && d.CompletedUtc < cutoffUtc
        );
        if (db.Database.IsRelational())
            return await old.ExecuteDeleteAsync(ct);

        var rows = await old.ToListAsync(ct);
        db.NotificationDeliveries.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }
}
