using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

/// <summary>
/// Preflight lúc khởi động (plan 017): chạy <c>&lt;cli&gt; --version</c> cho từng AI CLI và kiểm tra workspace ghi được.
/// Kết quả vào <see cref="CliAvailabilityRegistry"/> (router loại CLI thiếu). Nếu không CLI nào dùng được hoặc workspace
/// không ghi được, đặt <see cref="WorkerStatus.BlockedReason"/> để consumer không nhận job (job ở lại hàng đợi thay vì
/// bị thử lại rồi dead-letter). Phải đăng ký TRƯỚC consumer: host chờ StartAsync xong mới khởi động service kế tiếp.
/// </summary>
public sealed class CliPreflightService : IHostedService
{
    private readonly CliPreflight _preflight;
    private readonly CliAvailabilityRegistry _registry;
    private readonly WorkspaceOptions _workspace;
    private readonly WorkerStatus _status;
    private readonly ILogger<CliPreflightService> _logger;

    public CliPreflightService(
        CliPreflight preflight,
        CliAvailabilityRegistry registry,
        IOptions<WorkspaceOptions> workspace,
        WorkerStatus status,
        ILogger<CliPreflightService> logger
    )
    {
        _preflight = preflight;
        _registry = registry;
        _workspace = workspace.Value;
        _status = status;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var blockers = new List<string>();

        try
        {
            var results = await _preflight.ProbeAllAsync(cancellationToken);
            _registry.Report(results);

            foreach (var r in results)
            {
                if (r.Available)
                    _logger.LogInformation(
                        "AI CLI {Cli} khả dụng: {Version} (lệnh: {Executable})",
                        r.Cli,
                        r.Version,
                        r.Executable
                    );
                else
                    _logger.LogWarning(
                        "AI CLI {Cli} KHÔNG khả dụng (lệnh: {Executable}): {Error}. Router sẽ loại CLI này.",
                        r.Cli,
                        r.Executable,
                        r.Error
                    );
            }

            if (!_registry.AnyAvailable)
            {
                blockers.Add(
                    "Không có AI CLI nào khả dụng (xem cảnh báo preflight ở trên). Cài CLI vào image hoặc sửa AiCli:Providers:<cli>:Executable."
                );
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Preflight AI CLI gặp lỗi bất ngờ");
            blockers.Add($"Preflight AI CLI thất bại: {ex.GetType().Name}.");
        }

        var (writable, workspaceError) = WorkspaceRootProbe.Verify(_workspace.RootPath);
        if (!writable)
        {
            blockers.Add(workspaceError!);
        }

        if (blockers.Count > 0)
        {
            _status.BlockedReason = string.Join(" ", blockers);
            _logger.LogError("Worker sẽ KHÔNG nhận job: {Reason}", _status.BlockedReason);
        }
        else
        {
            _logger.LogInformation(
                "Preflight đạt: {Count} AI CLI khả dụng, workspace {Root} ghi được",
                _registry.Results.Count(r => r.Available),
                _workspace.RootPath
            );
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
