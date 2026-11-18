using System.Text.Json;
using Hrm.Domain.Audit;

namespace Hrm.Application.Abstractions.Audit;

/// <summary>Chủ thể thực hiện hành động. Null trong <see cref="AuditRecord.Actor"/> = lấy từ người gọi hiện tại (<c>ITenantContext</c>).</summary>
public sealed record AuditActor(string Type, string Id)
{
    public static AuditActor Worker(string workerId) => new(AuditActorTypes.Worker, workerId);

    public static AuditActor System(string component) => new(AuditActorTypes.System, component);

    public static AuditActor Anonymous { get; } = new(AuditActorTypes.Anonymous, "anonymous");
}

/// <summary>
/// Yêu cầu ghi một dòng audit. Mọi trường chuỗi và <see cref="Metadata"/> đều đi qua bộ làm sạch trước khi lưu,
/// nên người gọi không phải (và không thể) tự bỏ qua việc che secret. Chỉ đưa ID/tham chiếu vào metadata, không đưa nội dung người dùng.
/// </summary>
/// <param name="TenantId">Null = tenant của người gọi hiện tại; không có thì <see cref="Guid.Empty"/>.</param>
/// <param name="Actor">Null = người gọi hiện tại (tên API key); không có thì ẩn danh.</param>
/// <param name="CorrelationId">Null = <see cref="AuditContext.CorrelationId"/> của phạm vi hiện tại.</param>
public sealed record AuditRecord(
    string Action,
    string TargetType,
    string? TargetId = null,
    AuditOutcome Outcome = AuditOutcome.Success,
    IReadOnlyDictionary<string, object?>? Metadata = null,
    Guid? TenantId = null,
    AuditActor? Actor = null,
    string? CorrelationId = null
);

/// <summary>Bộ lọc truy vấn. Trường null = không lọc. <see cref="Action"/> kết thúc bằng <c>*</c> là khớp tiền tố (vd. <c>run.*</c>).</summary>
public sealed record AuditQuery(
    string? ActorId = null,
    string? Action = null,
    string? TargetType = null,
    string? TargetId = null,
    AuditOutcome? Outcome = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    int Take = AuditQuery.DefaultTake,
    string? Cursor = null,
    bool Ascending = false
)
{
    public const int DefaultTake = 50;
    public const int MaxTake = 200;
}

public sealed record AuditEntryDto(
    Guid Id,
    long Sequence,
    DateTime OccurredUtc,
    string ActorType,
    string ActorId,
    string Action,
    string TargetType,
    string? TargetId,
    AuditOutcome Outcome,
    string? CorrelationId,
    JsonElement? Metadata
);

/// <param name="NextCursor">Con trỏ trang kế tiếp (đưa lại vào <see cref="AuditQuery.Cursor"/>); null = hết dữ liệu.</param>
public sealed record AuditPage(IReadOnlyList<AuditEntryDto> Items, string? NextCursor);

/// <summary>Con trỏ không hợp lệ (không phải giá trị do hệ thống phát ra).</summary>
public sealed class InvalidAuditCursorException : ArgumentException
{
    public InvalidAuditCursorException()
        : base("Cursor is not valid.", "cursor") { }
}

/// <summary>
/// Nhật ký kiểm toán chỉ-thêm (plan 025). Cố ý KHÔNG có sửa/xoá: không có phương thức nào đổi hay gỡ một dòng đã ghi.
/// Lỗi khi ghi không bao giờ làm hỏng hành động chính (được log cảnh báo thay vì ném).
/// </summary>
public interface IAuditLog
{
    /// <summary>
    /// Đưa dòng vào unit of work hiện tại (cùng <c>DbContext</c> với repository): được lưu CÙNG transaction với lần
    /// <c>SaveChanges</c> kế tiếp, giống Outbox. Gọi TRƯỚC lời gọi lưu của repository. Hành động không thực sự xảy ra
    /// (lưu bị huỷ vì xung đột) thì dòng audit cũng không có.
    /// </summary>
    void Append(AuditRecord record);

    /// <summary>
    /// Ghi ngay, độc lập với unit of work hiện tại (phạm vi DI + ngữ cảnh hệ thống riêng). Dành cho sự kiện không đi kèm
    /// ghi dữ liệu nào (bị từ chối, loại message khỏi DLQ) hoặc đã xảy ra xong ở nơi khác.
    /// </summary>
    Task RecordAsync(AuditRecord record, CancellationToken ct);

    /// <summary>Truy vấn theo tenant của người gọi (tenant khác không bao giờ thấy). Con trỏ sai → <see cref="InvalidAuditCursorException"/>.</summary>
    Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken ct);
}

/// <summary>
/// Dọn audit quá hạn giữ (<see cref="AuditOptions.RetentionDays"/>). Đường xoá DUY NHẤT của bảng audit và chỉ theo tuổi:
/// dòng còn trong thời hạn giữ không bao giờ bị đụng tới.
/// </summary>
public interface IAuditRetention
{
    /// <summary>Trả số dòng đã xoá. Retention tắt (<c>RetentionDays</c> &lt;= 0) → 0 và không làm gì.</summary>
    Task<int> PurgeExpiredAsync(CancellationToken ct);
}
