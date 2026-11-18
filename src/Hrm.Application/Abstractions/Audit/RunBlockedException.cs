namespace Hrm.Application.Abstractions.Audit;

/// <summary>
/// Run bị chặn có chủ đích bởi một cơ chế an toàn (guardrail thay đổi — plan 023, quét secret đầu ra — plan 022,
/// chính sách). Worker thấy ngoại lệ này thì vẫn chuyển WorkRequest sang Failed như mọi lỗi run, nhưng ghi audit
/// <see cref="AuditActions.RunBlocked"/> (kết quả Denied, kèm <see cref="Reason"/>) thay vì <c>run.failed</c>.
/// </summary>
public class RunBlockedException : Exception
{
    /// <param name="reason">Mã lý do ngắn, ổn định, dùng được để lọc (vd. <c>secret_scan</c>, <c>guardrail</c>). Không chứa nội dung bị chặn.</param>
    /// <param name="message">Thông điệp cho người dùng (được che secret trước khi lưu vào WorkRequest).</param>
    public RunBlockedException(string reason, string message)
        : base(message) => Reason = reason;

    public string Reason { get; }
}
