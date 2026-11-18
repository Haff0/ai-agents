namespace Hrm.Application.Abstractions.Audit;

/// <summary>
/// Ngữ cảnh audit theo phạm vi DI (một request API hoặc một lần xử lý message của Worker): mã tương quan để các dòng audit
/// của cùng một luồng nối được với nhau và với log kỹ thuật. API gán bằng <c>TraceIdentifier</c>; Worker gán bằng
/// <c>CorrelationId</c> của sự kiện đang xử lý.
/// </summary>
public sealed class AuditContext
{
    public string? CorrelationId { get; set; }
}
