using System.Text.Json.Serialization;

namespace Hrm.Contracts.WorkRequests;

/// <summary>
/// Trạng thái WorkRequest trên đường truyền (API serialize enum dạng chuỗi; số nguyên vẫn được chấp nhận).
/// Thứ tự phải khớp <c>Hrm.Domain.Tasks.WorkRequestStatus</c>; test hợp đồng trong Hrm.Tests canh lệch.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WorkRequestState
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelling,
    Cancelled,
    AwaitingApproval,
}

public static class WorkRequestStateExtensions
{
    /// <summary>Trạng thái cuối: request sẽ không còn thay đổi (trừ khi retry).</summary>
    public static bool IsTerminal(this WorkRequestState state) =>
        state
            is WorkRequestState.Completed
                or WorkRequestState.Failed
                or WorkRequestState.Cancelled;
}

/// <summary>Thân <c>POST /api/work-requests</c>.</summary>
public sealed record CreateWorkRequestBody(
    string Title,
    string Description,
    string? RepoUrl = null,
    string? Branch = null,
    string? Mode = null,
    bool? UseContext = null,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
    )]
        bool DryRun = false,
    Guid? PreviewId = null,
    Guid? ProjectId = null,
    IReadOnlyList<RepoTargetBody>? Repos = null,
    IReadOnlyList<string>? IntegrationCommands = null
);

/// <summary>Phản hồi <c>POST /api/work-requests</c>.</summary>
public sealed record CreatedWorkRequest(Guid Id, string? CorrelationId = null);

/// <summary>Phản hồi <c>POST {id}/cancel</c> và <c>POST {id}/retry</c> (id có thể là request mới khi retry kiểu NewRequest).</summary>
public sealed record AcceptedWorkRequest(Guid Id);

/// <summary>Một dòng trong <c>GET /api/work-requests</c>.</summary>
public sealed record WorkRequestSummary(
    Guid Id,
    string Title,
    WorkRequestState Status,
    string? Summary,
    DateTime UpdatedUtc,
    string? Source = null,
    Guid? ScheduleId = null,
    Guid? ScheduleRunId = null
);

/// <summary>Phản hồi <c>GET /api/work-requests</c>.</summary>
public sealed record WorkRequestPage(
    IReadOnlyList<WorkRequestSummary> Items,
    int Total,
    int Skip,
    int Take
);

public sealed record AgentRunInfo(
    Guid Id,
    string? PackageId,
    string Cli,
    string Model,
    string Tier,
    string Status,
    DateTime StartedUtc,
    DateTime? EndedUtc,
    string? ResultJson,
    string? ErrorMessage,
    string? RoutingSource,
    IReadOnlyList<PolicyViolationInfo>? PolicyViolations = null,
    string? PromptTemplateId = null,
    int? PromptTemplateVersion = null,
    string? FailureKind = null,
    DateTime? RetryAfterUtc = null,
    Hrm.Contracts.WorkRequests.RepairSummaryInfo? RepairSummary = null,
    IReadOnlyList<Hrm.Contracts.WorkRequests.RepairAttemptInfo>? RepairAttempts = null,
    Guid? ReviewRoundId = null,
    string? RunKind = null,
    string? RepoAlias = null
);

public sealed record PolicyViolationInfo(string Rule, string Path, string Detail);

/// <summary>
/// Phản hồi <c>GET {id}</c> và <c>GET {id}/result</c>. <c>PurgedUtc</c> khác null khi nội dung (tóm tắt, kết quả, lỗi) đã bị dọn
/// theo chính sách lưu giữ dữ liệu (plan 018): <c>Summary</c>/<c>ResultJson</c>/<c>ErrorMessage</c> rỗng không có nghĩa là chưa từng có.
/// </summary>
public sealed record WorkRequestDetail(
    Guid Id,
    WorkRequestState Status,
    string? Summary,
    IReadOnlyList<AgentRunInfo> Runs,
    string? Title = null,
    string? RepoUrl = null,
    string? Branch = null,
    string? Mode = null,
    DateTime? PurgedUtc = null,
    ExternalRefInfo? ExternalRef = null,
    string? Source = null,
    Guid? ScheduleId = null,
    Guid? ScheduleRunId = null,
    IReadOnlyList<CandidateRunInfo>? Candidates = null,
    IReadOnlyList<ReviewRoundSummary>? ReviewRounds = null,
    IReadOnlyList<RepositoryResultInfo>? Repositories = null,
    string? LinkedPullRequestState = null
);

/// <summary>Dữ liệu của sự kiện SSE <c>status</c> từ <c>GET {id}/events</c>.</summary>
public sealed record WorkRequestStatusEvent(
    Guid Id,
    WorkRequestState Status,
    string? Summary,
    DateTime UpdatedUtc,
    string? Source = null,
    Guid? ScheduleId = null,
    Guid? ScheduleRunId = null
);

/// <summary>SSE `provider`: safe run metadata while WorkRequest status can remain Running.</summary>
public sealed record WorkRequestProviderEvent(Guid Id, IReadOnlyList<ProviderRunStateInfo> Runs);

public sealed record ProviderRunStateInfo(
    Guid RunId,
    string Status,
    string FailureKind,
    DateTime? RetryAfterUtc,
    string Cli,
    string Model
);

/// <summary>Repair budget charges are conservative reservations; physical CLI usage is kept on attempts/runs.</summary>
public sealed record RepairSummaryInfo(
    bool Passed,
    string Outcome,
    int Attempts,
    long ChargedTokens,
    decimal ChargedCostUsd
);

public sealed record RepairAttemptInfo(
    Guid Id,
    int Index,
    Guid? InvocationRunId,
    string Outcome,
    string FailureSignature,
    string? Summary,
    long? Tokens,
    decimal? CostUsd,
    string Cli,
    string Model,
    string Tier,
    DateTime StartedUtc,
    DateTime? EndedUtc
);

/// <summary>Immutable source link; credentials and internal connection names are never returned.</summary>
public sealed record ExternalRefInfo(string System, string Key, string Url);

public sealed record CandidateScoreInfo(
    bool BuildAndTestsPassed,
    bool ReviewAccepted,
    bool GuardrailViolation,
    int BaselineTests,
    int TotalTests,
    int BaselineExecuted,
    int ExecutedTests,
    int LintErrors,
    int DiffLines,
    decimal? CostUsd
);

public sealed record CandidateRunInfo(
    Guid Id,
    Guid GroupId,
    string PackageId,
    int Index,
    string Cli,
    string Model,
    string Verdict,
    string? Reason,
    CandidateScoreInfo? Score,
    decimal? CostUsd,
    DateTime StartedUtc,
    DateTime? EndedUtc
);

public sealed record WorkRequestCandidateEvent(Guid Id, IReadOnlyList<CandidateRunInfo> Candidates);

public sealed record ReviewRoundSummary(
    Guid Id,
    int Index,
    string TriggerKind,
    string State,
    string Outcome,
    string HeadSha,
    string? CommitSha,
    decimal BudgetUsd,
    decimal? CostUsd,
    string? SnapshotHash,
    string? ApprovedBy,
    DateTime? ApprovalExpiresUtc,
    DateTime CreatedUtc,
    DateTime UpdatedUtc
);

public sealed record WorkRequestReviewEvent(
    Guid Id,
    IReadOnlyList<ReviewRoundSummary> ReviewRounds
);

public sealed record RepoTargetBody(
    string Alias,
    string RepoUrl,
    string BaseBranch = "main",
    string Role = "dependent",
    IReadOnlyList<string>? DependsOn = null
);

/// <summary>Safe repository metadata only; patches, credentials and private cross-repo context are not exposed.</summary>
public sealed record RepositoryResultInfo(
    string Alias,
    string RepoUrl,
    string BaseBranch,
    string Role,
    IReadOnlyList<string> DependsOn,
    string State,
    string? BaseCommit,
    string? CommitSha,
    string? PullRequestUrl,
    int? PullRequestNumber,
    string? PullRequestState
);
