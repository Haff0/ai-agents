using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

/// <summary>
/// Định kỳ dọn workspace quá hạn trên volume (plan 017). WorkRequest đang Running/Cancelling (theo DB, đúng cả khi
/// có nhiều Worker dùng chung volume) không bao giờ bị dọn. Lỗi trong một lượt quét chỉ được log, không làm dừng host.
/// </summary>
public sealed class WorkspaceCleanupService : BackgroundService
{
    private readonly WorkspaceSweeper _sweeper;
    private readonly IServiceScopeFactory _scopes;
    private readonly WorkspaceOptions _options;
    private readonly ILogger<WorkspaceCleanupService> _logger;

    public WorkspaceCleanupService(
        WorkspaceSweeper sweeper,
        IServiceScopeFactory scopes,
        IOptions<WorkspaceOptions> options,
        ILogger<WorkspaceCleanupService> logger
    )
    {
        _sweeper = sweeper;
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.RetentionHours <= 0)
        {
            _logger.LogInformation(
                "Dọn workspace bị tắt (Workspace:RetentionHours={Hours})",
                _options.RetentionHours
            );
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.CleanupIntervalMinutes));
        _logger.LogInformation(
            "Dọn workspace dưới {Root}: giữ {Hours}h, quét mỗi {Interval}",
            _options.RootPath,
            _options.RetentionHours,
            interval
        );

        using var timer = new PeriodicTimer(interval);
        try
        {
            do
            {
                await SweepOnceAsync(stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Một lượt quét. Không ném (trừ khi bị huỷ); trả về kết quả rỗng khi lỗi.</summary>
    public async Task<WorkspaceSweepResult> SweepOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            // Công việc bảo trì xuyên tenant (plan 015): phải thấy trạng thái của MỌI tenant, nếu không request đang chạy của
            // tenant khác bị coi là không tồn tại và workspace của nó có thể bị dọn nhầm. Chỉ đọc trạng thái.
            scope
                .ServiceProvider.GetService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>()
                ?.SetSystem();
            var repo = scope.ServiceProvider.GetRequiredService<IWorkRepository>();

            var result = await _sweeper.SweepAsync(
                async (id, token) =>
                {
                    var state = await repo.GetStatusAsync(id, token);
                    return state
                        is { Status: WorkRequestStatus.Running or WorkRequestStatus.Cancelling };
                },
                ct
            );

            if (result.Removed > 0 || result.Failed > 0)
            {
                _logger.LogInformation(
                    "Dọn workspace: đã xóa {Removed}, lỗi {Failed}, còn mới {Fresh}, đang chạy {Active} (quét {Scanned})",
                    result.Removed,
                    result.Failed,
                    result.SkippedFresh,
                    result.SkippedActive,
                    result.Scanned
                );
            }

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Lượt dọn workspace thất bại; sẽ thử lại ở chu kỳ sau");
            return WorkspaceSweepResult.Empty;
        }
    }
}
