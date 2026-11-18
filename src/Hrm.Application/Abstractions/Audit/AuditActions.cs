namespace Hrm.Application.Abstractions.Audit;

/// <summary>
/// Tên hành động ghi vào nhật ký kiểm toán (plan 025), dạng <c>nhóm.động_từ</c>. Đây là hợp đồng với người đọc log/SIEM:
/// thêm tên mới thoải mái, nhưng KHÔNG đổi tên đã phát hành. Mô tả từng hành động: <c>documentation/audit-log.md</c>.
/// </summary>
public static class AuditActions
{
    // Truy cập
    /// <summary>Bị từ chối ở cổng xác thực/phân quyền (401, 403 do scope hoặc vai trò trong project).</summary>
    public const string AuthDenied = "auth.denied";

    // Yêu cầu công việc (API)
    public const string WorkRequestCreate = "workrequest.create";
    public const string WorkRequestCancel = "workrequest.cancel";
    public const string WorkRequestRetry = "workrequest.retry";

    // Chuyển trạng thái run (Worker/hệ thống)
    public const string RunStarted = "run.started";
    public const string RunCompleted = "run.completed";
    public const string RunFailed = "run.failed";
    public const string RunCancelled = "run.cancelled";
    public const string RunRequeued = "run.requeued";

    /// <summary>Run bị chặn bởi guardrail/quét secret/chính sách (xem <see cref="RunBlockedException"/>).</summary>
    public const string RunBlocked = "run.blocked";

    // Dự án và thành viên
    public const string ProjectCreate = "project.create";
    public const string ProjectUpdate = "project.update";
    public const string ProjectMemberUpsert = "project.member.upsert";
    public const string ProjectMemberRemove = "project.member.remove";

    // Vận hành hàng chờ lỗi (DLQ)
    public const string DlqReplay = "dlq.replay";
    public const string DlqDiscard = "dlq.discard";

    // Điều phối plan (plan 055)
    public const string PlanRunCreate = "planrun.create";
    public const string PlanRunDagUpdate = "planrun.dag.update";
    public const string PlanRunApprove = "planrun.approve";
    public const string PlanRunReject = "planrun.reject";
    public const string PlanRunPause = "planrun.pause";
    public const string PlanRunResume = "planrun.resume";
    public const string PlanRunCancel = "planrun.cancel";
    public const string PlanRunPackageRetry = "planrun.package.retry";
    public const string PlanRunPackageSkip = "planrun.package.skip";
    public const string PlanRunReplan = "planrun.replan";
}

/// <summary>Giá trị <c>TargetType</c> chuẩn.</summary>
public static class AuditTargetTypes
{
    public const string WorkRequest = "workrequest";
    public const string Project = "project";
    public const string DlqMessage = "dlq-message";
    public const string Endpoint = "endpoint";
    public const string PlanRun = "planrun";
}
