using Hrm.Contracts.WorkRequests;

namespace Hrm.Application.Abstractions.Plans;

/// <summary>
/// Điều khiển một PlanRun đã duyệt (plan 055 phase 11): tạm dừng, tiếp tục, huỷ, thử lại hoặc bỏ qua từng package. Mọi thao tác
/// idempotent, có audit và sự kiện; Worker nhận lệnh qua trạng thái trong DB nên không cần kênh riêng.
/// </summary>
public interface IPlanRunControl
{
    Task<PlanRunResult<PlanRunDetailDto>> PauseAsync(
        Guid projectId,
        Guid id,
        string actor,
        string? reason,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunDetailDto>> ResumeAsync(
        Guid projectId,
        Guid id,
        string actor,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunDetailDto>> CancelAsync(
        Guid projectId,
        Guid id,
        string actor,
        string? reason,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunDetailDto>> RetryPackageAsync(
        Guid projectId,
        Guid id,
        string packageId,
        string actor,
        CancellationToken ct
    );

    /// <summary>Đề xuất DAG chia lại (cần duyệt lại) khi package bị chặn; chỉ từ trạng thái Paused.</summary>
    Task<PlanRunResult<PlanRunDetailDto>> ReplanAsync(
        Guid projectId,
        Guid id,
        string actor,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunDetailDto>> SkipPackageAsync(
        Guid projectId,
        Guid id,
        string packageId,
        string actor,
        CancellationToken ct
    );
}
