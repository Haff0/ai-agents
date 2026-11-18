using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Audit;

/// <summary>
/// Dọn audit theo tuổi (plan 025 phase 4). Đây là đường xoá duy nhất của bảng AuditEntries: dòng còn trong thời hạn giữ
/// (<see cref="AuditOptions.Retention"/>, mặc định 365 ngày, dài hơn Outbox/Inbox 7 ngày và workspace 24 giờ) không bao giờ bị đụng tới.
/// Thời hạn này độc lập với job dọn dữ liệu run của plan 018 nên 018 chỉ cần gọi <see cref="IAuditRetention"/> hoặc để job nền của Worker chạy.
/// </summary>
public sealed class EfAuditRetention : IAuditRetention
{
    private readonly IServiceScopeFactory _scopes;
    private readonly AuditOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<EfAuditRetention>? _logger;

    public EfAuditRetention(
        IServiceScopeFactory scopes,
        AuditOptions options,
        TimeProvider? time = null,
        ILogger<EfAuditRetention>? logger = null
    )
    {
        _scopes = scopes;
        _options = options;
        _time = time ?? TimeProvider.System;
        _logger = logger;
    }

    public async Task<int> PurgeExpiredAsync(CancellationToken ct)
    {
        if (_options.Retention is not { } retention)
            return 0;

        var cutoff = _time.GetUtcNow().UtcDateTime - retention;
        using var scope = _scopes.CreateScope();
        // Công việc bảo trì xuyên tenant: ngữ cảnh hệ thống (bắt buộc với PurgeAuditEntriesOlderThanAsync).
        scope.ServiceProvider.GetService<ITenantContextAccessor>()?.SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var removed = await db.PurgeAuditEntriesOlderThanAsync(cutoff, ct);
        if (removed > 0)
            _logger?.LogInformation(
                "Đã dọn {Count} dòng audit cũ hơn {Cutoff:O} (giữ {Days} ngày).",
                removed,
                cutoff,
                retention.TotalDays
            );
        return removed;
    }
}
