using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Features.Dispatch;

namespace Hrm.Application.Abstractions.Plans;

public sealed class PlanRunWorkerOptions
{
    public const string SectionName = "PlanRuns:Worker";

    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 5;
    public int LeaseSeconds { get; set; } = 60;
    public int WatchSeconds { get; set; } = 3;
    public int MaxConcurrentRuns { get; set; } = 1;

    /// <summary>Tự đề xuất DAG chia lại khi package hết lượt thử mà vẫn bị chặn (vẫn cần người duyệt).</summary>
    public bool AutoReplan { get; set; } = true;

    /// <summary>Số lần chia lại tối đa cho một PlanRun.</summary>
    public int MaxReplans { get; set; } = 2;
}

/// <param name="Hooks">Móc tiến độ/ngân sách/kết quả khởi tạo do executor bền vững cấp.</param>
public sealed record PlanRunEngineInput(
    Guid TenantId,
    Guid ProjectId,
    Guid RunId,
    string PlanId,
    string BaseBranch,
    string? RepoUrl,
    IReadOnlyList<WorkPackage> Packages,
    PlanRunHooks Hooks,
    int MaxRuns
);

public sealed record PlanRunEngineResult(
    DispatchStatus Status,
    string? PausedReason,
    IReadOnlyList<PackageOutcome> Outcomes,
    string? IntegrationRepoPath,
    IReadOnlyList<PackageIssue> Issues
);

/// <summary>Cổng chạy một DAG đã được duyệt. Cài đặt thật bọc <see cref="PlanDispatcher"/>; test dùng engine giả.</summary>
public interface IPlanRunEngine
{
    Task<PlanRunEngineResult> RunAsync(PlanRunEngineInput input, CancellationToken ct);
}
