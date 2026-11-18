using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Hrm.Infrastructure.Sandbox.Docker;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

/// <summary>
/// Đăng ký TRƯỚC các consumer: nếu không có sandbox dùng được, hoặc NoSandbox bị chọn ở production,
/// <see cref="StartAsync"/> ném lỗi và Worker từ chối khởi động (plan 012).
/// </summary>
public sealed class SandboxStartupCheck : IHostedService
{
    private readonly SandboxStartupGuard _guard;

    public SandboxStartupCheck(SandboxStartupGuard guard) => _guard = guard;

    public async Task StartAsync(CancellationToken cancellationToken) =>
        await _guard.EnsureAsync(cancellationToken).ConfigureAwait(false);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Reaper (plan 012): lúc khởi động và định kỳ dọn container/mạng docker mồ côi theo nhãn đã quá hạn và thư mục scratch cũ,
/// kể cả của một Worker đã sập giữa run. Lỗi một lượt chỉ được log.
/// </summary>
public sealed class SandboxReaperService : BackgroundService
{
    private readonly SandboxReaper _reaper;
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly ILogger<SandboxReaperService> _logger;

    public SandboxReaperService(
        SandboxReaper reaper,
        IOptionsMonitor<SandboxOptions> options,
        ILogger<SandboxReaperService> logger
    )
    {
        _reaper = reaper;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reaper = _options.CurrentValue.Reaper;
        if (!reaper.Enabled)
        {
            _logger.LogInformation("Sandbox reaper bị tắt (Sandbox:Reaper:Enabled=false)");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, reaper.IntervalMinutes));
        using var timer = new PeriodicTimer(interval);
        try
        {
            do
            {
                try
                {
                    await _reaper.ReapOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Lượt dọn sandbox mồ côi thất bại; thử lại ở lượt sau");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }
    }
}
