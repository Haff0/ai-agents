using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;

namespace Hrm.Application.Features.WorkRequests.Lifecycle;

public enum ReplayOutcome
{
    Replayed,
    NotFound,

    /// <summary>Không phát lại được (không đọc được WorkRequestId, request không còn ở trạng thái Failed...); message vẫn nằm trong DLQ.</summary>
    NotReplayable,
}

public sealed record ReplayResult(
    string MessageId,
    ReplayOutcome Outcome,
    Guid? WorkRequestId = null,
    string? Detail = null
);

public sealed record ReplayAllResult(
    int Replayed,
    int Skipped,
    IReadOnlyList<ReplayResult> Results
);

/// <summary>
/// Công cụ quản trị DLQ: xem, phát lại (đưa WorkRequest Failed về Queued qua Outbox) và loại bỏ.
/// DLQ là một queue chung cho mọi tenant nên mỗi người gọi chỉ thấy/đụng được message của tenant mình
/// (plan 015); message không xác định được tenant (message cũ trước plan 015, hoặc hỏng) chỉ thuộc tenant mặc định.
/// </summary>
public sealed class DeadLetterAdminHandler
{
    public const int MaxList = 200;

    private readonly IDeadLetterQueue _dlq;
    private readonly IWorkRepository _repo;
    private readonly IEventOutbox _outbox;
    private readonly ITenantContext? _tenant;
    private readonly IAuditLog? _audit;

    /// <param name="tenant">Null (dựng tay, test) hoặc ngữ cảnh hệ thống = thấy toàn bộ DLQ.</param>
    /// <param name="audit">Nhật ký kiểm toán (plan 025): ghi <c>dlq.replay</c> và <c>dlq.discard</c>.</param>
    public DeadLetterAdminHandler(
        IDeadLetterQueue dlq,
        IWorkRepository repo,
        IEventOutbox outbox,
        ITenantContext? tenant = null,
        IAuditLog? audit = null
    )
    {
        _dlq = dlq;
        _repo = repo;
        _outbox = outbox;
        _tenant = tenant;
        _audit = audit;
    }

    public async Task<IReadOnlyList<DeadLetterEntry>> ListAsync(int max, CancellationToken ct)
    {
        var entries = await _dlq.ListAsync(Math.Clamp(max, 1, MaxList), ct);
        return entries.Where(Visible).ToList();
    }

    public async Task<ReplayResult> ReplayAsync(
        string messageId,
        string correlationId,
        CancellationToken ct
    )
    {
        await using var message = await _dlq.TakeAsync(messageId, ct);
        if (message is null)
            return new ReplayResult(messageId, ReplayOutcome.NotFound);

        var (request, refusal) = await FindReplayableAsync(message, messageId, ct);
        if (refusal is not null)
        {
            await message.RequeueAsync(ct);
            return refusal;
        }
        return await RequeueRequestAsync(message, request!, new(messageId, correlationId), ct);
    }

    /// <summary>Request mà message trỏ tới, hoặc lý do không phát lại được (message được trả về DLQ ở caller).</summary>
    private async Task<(WorkRequest? Request, ReplayResult? Refusal)> FindReplayableAsync(
        IDeadLetterMessage message,
        string messageId,
        CancellationToken ct
    )
    {
        if (!Visible(message.Entry))
            // Của tenant khác: không tiết lộ sự tồn tại.
            return (null, new ReplayResult(messageId, ReplayOutcome.NotFound));

        if (!TryReadWorkRequestId(message.Body, out var workRequestId))
            return (
                null,
                NotReplayable(messageId, null, "Không đọc được WorkRequestId từ nội dung message.")
            );

        var request = await _repo.GetAsync(workRequestId, ct);
        if (request is null)
            return (
                null,
                NotReplayable(messageId, workRequestId, "WorkRequest không còn tồn tại.")
            );

        if (request.Status != WorkRequestStatus.Failed)
            return (
                null,
                NotReplayable(
                    messageId,
                    workRequestId,
                    $"Chỉ phát lại được request Failed (hiện tại: {request.Status}). Dùng discard nếu message đã cũ."
                )
            );

        if (request.PurgedAt is not null)
            return (
                null,
                NotReplayable(
                    messageId,
                    workRequestId,
                    "Nội dung request đã bị dọn theo chính sách lưu giữ dữ liệu (Retention). Dùng discard để loại message."
                )
            );
        return (request, null);
    }

    private static ReplayResult NotReplayable(
        string messageId,
        Guid? workRequestId,
        string reason
    ) => new(messageId, ReplayOutcome.NotReplayable, workRequestId, reason);

    /// <summary>Id message DLQ và mã tương quan của lần phát lại.</summary>
    private readonly record struct ReplayContext(string MessageId, string CorrelationId);

    private async Task<ReplayResult> RequeueRequestAsync(
        IDeadLetterMessage message,
        WorkRequest request,
        ReplayContext context,
        CancellationToken ct
    )
    {
        var (messageId, correlationId) = context;
        var workRequestId = request.Id;
        // Sự kiện mới (EventId mới) để Inbox không coi là bản trùng; ghi cùng transaction với việc đưa request về Queued.
        _outbox.Enqueue(
            new WorkRequestCreatedEvent(
                Guid.NewGuid(),
                DateTime.UtcNow,
                correlationId,
                workRequestId,
                request.Title,
                request.TenantId,
                request.ProjectId
            )
        );
        request.Requeue();
        // Audit (plan 025): cùng transaction với việc đưa request về Queued. Đối tượng là WorkRequest; messageId nằm trong metadata.
        _audit?.Append(
            new AuditRecord(
                AuditActions.DlqReplay,
                AuditTargetTypes.WorkRequest,
                workRequestId.ToString("D"),
                Metadata: new Dictionary<string, object?>
                {
                    ["messageId"] = messageId,
                    ["projectId"] = request.ProjectId,
                },
                TenantId: request.TenantId,
                CorrelationId: correlationId
            )
        );
        try
        {
            await _repo.UpdateAsync(request, ct);
        }
        catch (ConcurrencyConflictException)
        {
            await message.RequeueAsync(ct);
            return NotReplayable(
                messageId,
                workRequestId,
                "Request vừa bị thay đổi bởi tiến trình khác, hãy thử lại."
            );
        }

        // Chỉ xoá khỏi DLQ sau khi DB đã commit; chết giữa chừng thì lần phát lại sau sẽ thấy request không còn Failed.
        await message.AckAsync(ct);
        return new ReplayResult(messageId, ReplayOutcome.Replayed, workRequestId);
    }

    public async Task<ReplayAllResult> ReplayAllAsync(
        int max,
        string correlationId,
        CancellationToken ct
    )
    {
        var entries = await ListAsync(max, ct);
        var results = new List<ReplayResult>();
        foreach (var entry in entries)
            results.Add(await ReplayAsync(entry.MessageId, correlationId, ct));
        return new ReplayAllResult(
            results.Count(r => r.Outcome == ReplayOutcome.Replayed),
            results.Count(r => r.Outcome != ReplayOutcome.Replayed),
            results
        );
    }

    /// <summary>Loại message khỏi DLQ mà không phát lại (message đã cũ/không còn ý nghĩa).</summary>
    public async Task<bool> DiscardAsync(string messageId, CancellationToken ct)
    {
        await using var message = await _dlq.TakeAsync(messageId, ct);
        if (message is null)
            return false;
        if (!Visible(message.Entry))
        {
            await message.RequeueAsync(ct);
            return false;
        }

        await message.AckAsync(ct);

        // Loại message không đi kèm ghi DB nào nên ghi audit độc lập, sau khi đã xoá khỏi DLQ.
        if (_audit is not null)
        {
            await _audit.RecordAsync(
                new AuditRecord(
                    AuditActions.DlqDiscard,
                    AuditTargetTypes.DlqMessage,
                    messageId,
                    Metadata: new Dictionary<string, object?>
                    {
                        ["kind"] = message.Entry.Kind,
                        ["workRequestId"] = TryReadWorkRequestId(message.Body, out var wr)
                            ? wr
                            : null,
                    },
                    TenantId: _tenant is { IsSystem: false, TenantId: { } tenantId }
                        ? tenantId
                        : null
                ),
                ct
            );
        }
        return true;
    }

    private bool Visible(DeadLetterEntry entry)
    {
        if (_tenant is null || _tenant.IsSystem)
            return true;
        if (_tenant.TenantId is not { } caller)
            return false; // fail-closed như phần còn lại của plan 015
        return entry.TenantId is { } owner && owner != Guid.Empty
            ? owner == caller
            : caller == DefaultIds.TenantId;
    }

    public static bool TryReadWorkRequestId(string body, out Guid id) =>
        TryReadGuid(body, "WorkRequestId", out id);

    public static bool TryReadGuid(string body, string property, out Guid value)
    {
        value = Guid.Empty;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (!string.Equals(p.Name, property, StringComparison.OrdinalIgnoreCase))
                    continue;
                return p.Value.ValueKind == JsonValueKind.String
                    && Guid.TryParse(p.Value.GetString(), out value)
                    && value != Guid.Empty;
            }
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
