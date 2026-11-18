using Hrm.Application.Abstractions.Messaging;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Messaging.Outbox;

/// <summary>
/// Gửi một lô OutboxMessage lên broker. Trên Postgres, lô được khoá bằng <c>FOR UPDATE SKIP LOCKED</c> trong một
/// transaction nên nhiều dispatcher (nhiều instance API/Worker) không bao giờ lấy trùng một bản ghi.
/// Gửi xong (broker confirm) mới đánh dấu <see cref="OutboxMessage.ProcessedUtc"/>; chết giữa chừng thì bản ghi
/// còn nguyên và được gửi lại (at-least-once) — consumer chống trùng bằng Inbox.
/// </summary>
public sealed class OutboxProcessor
{
    // Provider không quan hệ (InMemory của test/dev) không có khoá hàng: tuần tự hoá trong process.
    private static readonly SemaphoreSlim NonRelationalGate = new(1, 1);

    private readonly AppDbContext _db;
    private readonly IMessagePublisher _publisher;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OutboxProcessor>? _logger;

    public OutboxProcessor(
        AppDbContext db,
        IMessagePublisher publisher,
        OutboxOptions options,
        TimeProvider? time = null,
        ILogger<OutboxProcessor>? logger = null
    )
    {
        _db = db;
        _publisher = publisher;
        _options = options;
        _time = time ?? TimeProvider.System;
        _logger = logger;
    }

    /// <returns>Số message đã gửi thành công trong lô (để dispatcher biết còn việc hay không).</returns>
    public async Task<int> DispatchBatchAsync(CancellationToken ct)
    {
        var relational = _db.Database.IsRelational();
        if (!relational)
            await NonRelationalGate.WaitAsync(ct);
        IDbContextTransaction? tx = null;
        try
        {
            if (relational)
                tx = await _db.Database.BeginTransactionAsync(ct);

            var now = _time.GetUtcNow().UtcDateTime;
            var batch = await ClaimAsync(now, ct);
            var (published, interrupted) = await PublishBatchAsync(batch, ct);

            // Lưu bằng token không huỷ được: message đã gửi phải được đánh dấu để không gửi lại không cần thiết.
            await _db.SaveChangesAsync(CancellationToken.None);
            if (tx is not null)
                await tx.CommitAsync(CancellationToken.None);

            if (interrupted is not null)
                throw interrupted;
            return published;
        }
        finally
        {
            if (tx is not null)
                await tx.DisposeAsync();
            if (!relational)
                NonRelationalGate.Release();
        }
    }

    /// <summary>Gửi lần lượt từng message của lô; trả số đã gửi và lỗi huỷ (nếu bị ngắt giữa chừng) để bên gọi lưu trước khi ném lại.</summary>
    private async Task<(int Published, OperationCanceledException? Interrupted)> PublishBatchAsync(
        List<OutboxMessage> batch,
        CancellationToken ct
    )
    {
        var published = 0;
        foreach (var m in batch)
        {
            m.Attempts++;
            try
            {
                await _publisher.PublishAsync(
                    new OutboundMessage(m.Id, m.RoutingKey, m.Type, m.Payload, m.CorrelationId),
                    ct
                );
                m.ProcessedUtc = _time.GetUtcNow().UtcDateTime;
                m.LastError = null;
                published++;
            }
            catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
            {
                m.Attempts--; // chưa biết kết quả, không tính là một lần thử
                return (published, ex);
            }
            catch (Exception ex)
            {
                RecordFailure(m, ex);

                // Broker sập/chậm hoặc lỗi lạ: dừng cả lô thay vì dội thêm. Chỉ lỗi riêng của message
                // (nack, không định tuyến được) mới bỏ qua và đi tiếp để một message "độc" không chặn hàng đợi.
                if (ex is not EventPublishException { IsInfrastructureFailure: false })
                    break;
            }
        }
        return (published, null);
    }

    private void RecordFailure(OutboxMessage m, Exception ex)
    {
        m.LastError = Truncate(ex.Message, 2000);
        m.NextAttemptUtc = _time.GetUtcNow().UtcDateTime + _options.BackoffFor(m.Attempts);
        _logger?.LogWarning(
            ex,
            "Outbox: gửi {Type} {MessageId} thất bại (lần {Attempts}); thử lại sau {Backoff}.",
            m.Type,
            m.Id,
            m.Attempts,
            _options.BackoffFor(m.Attempts)
        );
    }

    private async Task<List<OutboxMessage>> ClaimAsync(DateTime now, CancellationToken ct)
    {
        var size = _options.EffectiveBatchSize;
        var set = _db.Set<OutboxMessage>();

        if (_db.Database.IsNpgsql())
        {
            return await set.FromSql(
                    $"""
                    SELECT * FROM "OutboxMessages"
                    WHERE "ProcessedUtc" IS NULL AND "NextAttemptUtc" <= {now}
                    ORDER BY "CreatedUtc", "Id"
                    LIMIT {size}
                    FOR UPDATE SKIP LOCKED
                    """
                )
                .ToListAsync(ct);
        }

        return await set.Where(x => x.ProcessedUtc == null && x.NextAttemptUtc <= now)
            .OrderBy(x => x.CreatedUtc)
            .ThenBy(x => x.Id)
            .Take(size)
            .ToListAsync(ct);
    }

    /// <summary>Dọn bản ghi đã gửi quá hạn lưu giữ để bảng không phình to.</summary>
    public async Task<int> PurgeAsync(CancellationToken ct)
    {
        var cutoff = _time.GetUtcNow().UtcDateTime - _options.Retention;
        var set = _db.Set<OutboxMessage>();
        if (_db.Database.IsRelational())
            return await set.Where(x => x.ProcessedUtc != null && x.ProcessedUtc < cutoff)
                .ExecuteDeleteAsync(ct);

        var old = await set.Where(x => x.ProcessedUtc != null && x.ProcessedUtc < cutoff)
            .ToListAsync(ct);
        set.RemoveRange(old);
        await _db.SaveChangesAsync(ct);
        return old.Count;
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}
