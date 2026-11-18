using Hrm.Contracts.WorkRequests;

namespace Hrm.Application.Abstractions.Plans;

public enum PlanRunOutcome
{
    Ok,
    NotFound,

    /// <summary>Sai trạng thái, sai phiên bản DAG hoặc sai hash snapshot (HTTP 409).</summary>
    Conflict,

    /// <summary>Đầu vào không hợp lệ (HTTP 400/422).</summary>
    Invalid,

    /// <summary>Người duyệt không được phép (HTTP 403), vd. chính người tạo.</summary>
    Forbidden,
}

public sealed record PlanRunResult<T>(PlanRunOutcome Outcome, T? Value, string? Error = null)
{
    public static PlanRunResult<T> Ok(T value) => new(PlanRunOutcome.Ok, value);

    public static PlanRunResult<T> Fail(PlanRunOutcome outcome, string error) =>
        new(outcome, default, error);
}

/// <param name="RepoUrl">Repo của project (nguồn plan khi <c>source=repo</c>).</param>
public sealed record PlanRunProject(Guid ProjectId, string? RepoUrl, string DefaultBranch);

/// <summary>Tạo, xem, sửa DAG và duyệt PlanRun (plan 055 phase 8). Không chạy gì; chạy là việc của Worker (phase 9).</summary>
public interface IPlanRunService
{
    Task<PlanRunResult<PlanRunDetailDto>> CreateAsync(
        PlanRunProject project,
        CreatePlanRunRequest request,
        string actor,
        CancellationToken ct
    );

    Task<IReadOnlyList<PlanRunSummaryDto>> ListAsync(
        Guid projectId,
        int take,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunDetailDto>> GetAsync(
        Guid projectId,
        Guid id,
        int? dagVersion,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunDetailDto>> UpdateDagAsync(
        Guid projectId,
        Guid id,
        UpdatePlanRunDagRequest request,
        string actor,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunDetailDto>> ApproveAsync(
        Guid projectId,
        Guid id,
        string expectedHash,
        string actor,
        string? reason,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunEventsPage>> ReadEventsAsync(
        Guid projectId,
        Guid id,
        long after,
        int take,
        CancellationToken ct
    );

    Task<PlanRunResult<IReadOnlyList<PlanPackageFileDto>>> ExportPackagesAsync(
        Guid projectId,
        Guid id,
        int? dagVersion,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunDetailDto>> ImportPackagesAsync(
        Guid projectId,
        Guid id,
        ImportPlanPackagesRequest request,
        string actor,
        CancellationToken ct
    );

    Task<PlanRunResult<PlanRunDetailDto>> RejectAsync(
        Guid projectId,
        Guid id,
        string expectedHash,
        string actor,
        string? reason,
        CancellationToken ct
    );
}
