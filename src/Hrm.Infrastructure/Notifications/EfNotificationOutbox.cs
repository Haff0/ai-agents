using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Features.Notifications;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Notifications;

/// <summary>
/// Ghi <see cref="NotificationDelivery"/> qua chính <see cref="AppDbContext"/> mà repository đang dùng (scoped), nên các hàng
/// được lưu cùng transaction với thay đổi trạng thái WorkRequest ở lần SaveChanges kế tiếp. Một sự kiện = một EventId,
/// một hàng cho mỗi subscription khớp.
/// </summary>
public sealed class EfNotificationOutbox : INotificationOutbox
{
    private readonly AppDbContext _db;
    private readonly NotificationOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<EfNotificationOutbox>? _logger;

    public EfNotificationOutbox(
        AppDbContext db,
        NotificationOptions options,
        TimeProvider? time = null,
        ILogger<EfNotificationOutbox>? logger = null
    )
    {
        _db = db;
        _options = options;
        _time = time ?? TimeProvider.System;
        _logger = logger;
    }

    public async Task EnqueueAsync(
        NotificationEventType type,
        WorkRequest request,
        string correlationId,
        CancellationToken ct
    )
    {
        List<NotificationDelivery> rows;
        try
        {
            // Không có subscription nào cho (tenant, project) thì không tốn gì thêm; lọc loại sự kiện làm trong bộ nhớ
            // (số subscription mỗi tenant bị chặn bởi giới hạn mỗi API key).
            var candidates = await _db
                .NotificationSubscriptions.AsNoTracking()
                .Where(s =>
                    s.TenantId == request.TenantId
                    && (s.ProjectId == null || s.ProjectId == request.ProjectId)
                )
                .ToListAsync(ct);
            var matching = candidates
                .Where(s => s.Matches(request.TenantId, request.ProjectId, type))
                .ToList();
            if (matching.Count == 0)
                return;

            var now = _time.GetUtcNow().UtcDateTime;
            var evt = NotificationEventBuilder.Build(type, request, correlationId, _options, now);
            var payload = evt.ToJson();
            rows = matching
                .Select(s =>
                    NotificationDelivery.Create(
                        Guid.NewGuid(),
                        request.TenantId,
                        s.Id,
                        evt.EventId,
                        request.Id,
                        evt.Type,
                        payload,
                        now
                    )
                )
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Lỗi hạ tầng thông báo không bao giờ được làm hỏng việc đổi trạng thái request (nếu không, một run AI
            // đã chạy xong có thể bị chạy lại chỉ vì không tra được danh sách subscription).
            _logger?.LogError(
                ex,
                "Không ghi được thông báo {Type} cho WorkRequest {Id}; bỏ qua để không ảnh hưởng trạng thái request.",
                type,
                request.Id
            );
            return;
        }

        _db.NotificationDeliveries.AddRange(rows);
    }
}
