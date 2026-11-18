using Hrm.Application.Abstractions.Leasing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Leasing;

/// <summary>Định kỳ thu hồi WorkRequest mồ côi (lease hết hạn). Chạy trong Worker; nhiều Worker chạy song song vẫn an toàn.</summary>
public sealed class LeaseReaper : BackgroundService
{
    private readonly IWorkLeaseStore _store;
    private readonly LeaseOptions _options;
    private readonly ILogger<LeaseReaper> _logger;

    public LeaseReaper(IWorkLeaseStore store, LeaseOptions options, ILogger<LeaseReaper> logger)
    {
        _store = store;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "LeaseReaper bắt đầu: lease={Lease} chu kỳ={Interval} tối đa {Max} lần nhận chạy.",
            _options.LeaseDuration,
            _options.ReaperInterval,
            _options.LeaseMaxAttempts
        );

        using var timer = new PeriodicTimer(_options.ReaperInterval);
        try
        {
            do
            {
                try
                {
                    await _store.ReclaimExpiredAsync(
                        _options.LeaseMaxAttempts,
                        _options.ReaperBatchSize,
                        stoppingToken
                    );
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "LeaseReaper gặp lỗi; thử lại ở chu kỳ sau.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }
}

public static class LeasingServiceCollectionExtensions
{
    /// <summary>Đăng ký cấu hình lease (mục <c>Worker</c>) và kho lease; dùng chung cho API và Worker.</summary>
    public static IServiceCollection AddWorkLeasing(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var options = new LeaseOptions();
        configuration.GetSection(LeaseOptions.SectionName).Bind(options);
        if (string.IsNullOrWhiteSpace(options.OwnerId))
            options.OwnerId = new LeaseOptions().OwnerId;

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IWorkLeaseStore, WorkLeaseStore>();
        return services;
    }

    /// <summary>Chạy reaper trong tiến trình này (gọi từ Worker).</summary>
    public static IServiceCollection AddLeaseReaper(this IServiceCollection services) =>
        services.AddHostedService<LeaseReaper>();
}
