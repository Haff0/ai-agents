using System.Globalization;
using System.Text.Json;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Audit;
using Hrm.Domain.Audit;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Audit;

/// <summary>
/// Nhật ký audit trên bảng <c>AuditEntries</c>. Chỉ-thêm: lớp này không có (và không thể có) đường sửa/xoá một dòng đã ghi;
/// <see cref="AppDbContext"/> còn từ chối lưu bất kỳ thay đổi nào lên <see cref="AuditEntry"/> đã tồn tại.
/// Mọi giá trị đi qua <see cref="AuditMetadataSanitizer"/> trước khi lưu. Lỗi ghi chỉ được log cảnh báo, không ném.
/// </summary>
public sealed class EfAuditLog : IAuditLog
{
    private static readonly TimeSpan IndependentWriteTimeout = TimeSpan.FromSeconds(5);

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenant;
    private readonly IServiceScopeFactory? _scopes;
    private readonly AuditContext? _context;
    private readonly TimeProvider _time;
    private readonly ILogger<EfAuditLog>? _logger;

    /// <param name="tenant">Null (dựng tay/test) = ngữ cảnh hệ thống, khớp mặc định của <see cref="AppDbContext"/>.</param>
    /// <param name="scopes">
    /// Dùng cho <see cref="RecordAsync"/> (ghi độc lập). Null (dựng tay/test) = ghi thẳng bằng <paramref name="db"/>.
    /// </param>
    public EfAuditLog(
        AppDbContext db,
        ITenantContext? tenant = null,
        IServiceScopeFactory? scopes = null,
        AuditContext? context = null,
        TimeProvider? time = null,
        ILogger<EfAuditLog>? logger = null
    )
    {
        _db = db;
        _tenant = tenant ?? SystemTenantContext.Instance;
        _scopes = scopes;
        _context = context;
        _time = time ?? TimeProvider.System;
        _logger = logger;
    }

    public void Append(AuditRecord record)
    {
        try
        {
            var entry = Build(record);

            // Chỉ stage được dòng của đúng tenant đang gọi (hoặc ngữ cảnh hệ thống): dòng khác tenant sẽ làm SaveChanges của
            // hành động chính ném TenantIsolationException. Audit không được phá hành động chính nên bỏ qua và báo.
            if (!_tenant.IsSystem && entry.TenantId != _tenant.TenantId)
            {
                _logger?.LogWarning(
                    "Bỏ qua audit {Action}: tenant {EntryTenant} không khớp ngữ cảnh gọi {CallerTenant}; dùng RecordAsync cho dòng không thuộc tenant của người gọi.",
                    record.Action,
                    entry.TenantId,
                    _tenant.TenantId
                );
                return;
            }

            _db.AuditEntries.Add(entry);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(
                ex,
                "Không stage được audit {Action}; hành động chính vẫn tiếp tục.",
                record.Action
            );
        }
    }

    public async Task RecordAsync(AuditRecord record, CancellationToken ct)
    {
        AuditEntry? entry = null;
        try
        {
            entry = Build(record);

            if (_scopes is null)
            {
                _db.AuditEntries.Add(entry);
                await _db.SaveChangesAsync(ct);
                return;
            }

            // Phạm vi riêng + ngữ cảnh hệ thống: không lẫn vào thay đổi đang chờ của DbContext request, và ghi được dòng
            // không có tenant (request chưa xác thực). Chặn treo: tối đa vài giây, độc lập với việc client bỏ kết nối.
            using var timeout = new CancellationTokenSource(IndependentWriteTimeout);
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetService<ITenantContextAccessor>()?.SetSystem();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AuditEntries.Add(entry);
            await db.SaveChangesAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            if (
                entry is not null
                && _scopes is null
                && _db.Entry(entry).State != EntityState.Detached
            )
                _db.Entry(entry).State = EntityState.Detached; // không để dòng hỏng nằm lại trong DbContext dùng chung

            _logger?.LogWarning(
                ex,
                "Không ghi được audit {Action} cho {TargetType}/{TargetId}.",
                record.Action,
                record.TargetType,
                record.TargetId
            );
        }
    }

    public async Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken ct)
    {
        var take =
            query.Take <= 0 ? AuditQuery.DefaultTake : Math.Min(query.Take, AuditQuery.MaxTake);

        IQueryable<AuditEntry> rows = _db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.ActorId))
            rows = rows.Where(x => x.ActorId == query.ActorId);
        if (!string.IsNullOrWhiteSpace(query.TargetType))
            rows = rows.Where(x => x.TargetType == query.TargetType);
        if (!string.IsNullOrWhiteSpace(query.TargetId))
            rows = rows.Where(x => x.TargetId == query.TargetId);
        if (query.Outcome is { } outcome)
            rows = rows.Where(x => x.Outcome == outcome);
        if (query.FromUtc is { } from)
            rows = rows.Where(x => x.OccurredUtc >= from);
        if (query.ToUtc is { } to)
            rows = rows.Where(x => x.OccurredUtc < to);

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            if (query.Action.EndsWith('*'))
            {
                var prefix = query.Action[..^1];
                rows = rows.Where(x => x.Action.StartsWith(prefix));
            }
            else
            {
                rows = rows.Where(x => x.Action == query.Action);
            }
        }

        if (ParseCursor(query.Cursor) is { } after)
            rows = query.Ascending
                ? rows.Where(x => x.Sequence > after)
                : rows.Where(x => x.Sequence < after);

        rows = query.Ascending
            ? rows.OrderBy(x => x.Sequence)
            : rows.OrderByDescending(x => x.Sequence);

        // Đọc dư một dòng để biết còn trang sau mà không cần COUNT trên bảng lớn.
        var page = await rows.Take(take + 1).ToListAsync(ct);
        var hasMore = page.Count > take;
        if (hasMore)
            page.RemoveAt(take);

        return new AuditPage(
            page.Select(ToDto).ToList(),
            hasMore ? page[^1].Sequence.ToString(CultureInfo.InvariantCulture) : null
        );
    }

    private AuditEntry Build(AuditRecord r)
    {
        var actor = r.Actor ?? ResolveCaller();
        return AuditEntry.Create(
            tenantId: r.TenantId ?? _tenant.TenantId ?? Guid.Empty,
            occurredUtc: _time.GetUtcNow().UtcDateTime,
            actorType: actor.Type,
            actorId: Text(actor.Id, AuditEntry.MaxActorIdLength) ?? AuditActor.Anonymous.Id,
            action: Text(r.Action, AuditEntry.MaxActionLength) ?? "unknown",
            targetType: Text(r.TargetType, AuditEntry.MaxTargetTypeLength) ?? "unknown",
            targetId: Text(r.TargetId, AuditEntry.MaxTargetIdLength),
            outcome: r.Outcome,
            correlationId: Text(
                r.CorrelationId ?? _context?.CorrelationId,
                AuditEntry.MaxCorrelationIdLength
            ),
            metadataJson: AuditMetadataSanitizer.ToJson(r.Metadata)
        );
    }

    private AuditActor ResolveCaller()
    {
        if (_tenant.IsSystem)
            return AuditActor.System(_tenant.SubjectId ?? "system");
        return string.IsNullOrWhiteSpace(_tenant.SubjectId)
            ? AuditActor.Anonymous
            : new AuditActor(AuditActorTypes.ApiKey, _tenant.SubjectId);
    }

    private static string? Text(string? value, int max) =>
        AuditMetadataSanitizer.SanitizeText(value, max);

    private static long? ParseCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
            return null;
        if (
            long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && value > 0
        )
            return value;
        throw new InvalidAuditCursorException();
    }

    private static AuditEntryDto ToDto(AuditEntry e)
    {
        JsonElement? metadata = null;
        if (!string.IsNullOrEmpty(e.MetadataJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(e.MetadataJson);
                metadata = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                // Dòng cũ/hỏng: trả về không kèm metadata thay vì làm hỏng cả trang.
            }
        }

        return new AuditEntryDto(
            e.Id,
            e.Sequence,
            e.OccurredUtc,
            e.ActorType,
            e.ActorId,
            e.Action,
            e.TargetType,
            e.TargetId,
            e.Outcome,
            e.CorrelationId,
            metadata
        );
    }
}
