namespace Hrm.Contracts.WorkRequests;

/// <summary>
/// Bản chiếu an toàn của một lần dispatch nhiều package (plan 003), lưu theo anchor WorkRequest để dashboard vẽ DAG
/// (plan 009). Không chứa log build hay nội dung finding của reviewer; lý do đã qua redaction.
/// </summary>
/// <param name="Status">Completed | Incomplete | VerificationFailed | Cancelled.</param>
/// <param name="Levels">Các tầng của DAG theo thứ tự chạy; mỗi tầng là danh sách id package chạy song song được.</param>
public sealed record DispatchReportInfo(
    Guid WorkRequestId,
    string PlanId,
    string Status,
    bool Green,
    bool Cancelled,
    string BaseBranch,
    string? IntegrationBranch,
    DateTimeOffset StartedUtc,
    double DurationSeconds,
    int MaxParallel,
    int PeakParallel,
    int MaxRuns,
    int RunsUsed,
    bool? BuildPassed,
    IReadOnlyList<IReadOnlyList<string>> Levels,
    IReadOnlyList<string> Merged,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<DispatchPackageInfo> Packages,
    decimal? TotalCostUsd,
    DateTime UpdatedUtc
);

/// <param name="Status">Accepted | Rejected | Failed | Blocked | Cancelled | ... (PackageOutcomeStatus).</param>
/// <param name="Merge">merged | conflict | not-merged.</param>
/// <param name="Findings">Số finding của reviewer (chỉ đếm, không trả nội dung).</param>
public sealed record DispatchPackageInfo(
    string Id,
    string Title,
    string Role,
    string Status,
    string? Tier,
    string? Cli,
    string? Model,
    int Runs,
    int Escalations,
    int ReviewRounds,
    int Rejections,
    double DurationSeconds,
    string? Branch,
    string Merge,
    string? Reason,
    IReadOnlyList<string> DependsOn,
    int Findings
);
