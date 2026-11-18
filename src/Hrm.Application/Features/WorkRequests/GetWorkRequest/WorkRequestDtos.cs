using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.WorkRequests.GetWorkRequest;

public sealed record WorkRequestDto(
    Guid Id,
    string Title,
    WorkRequestStatus Status,
    string? Summary,
    DateTime UpdatedUtc,
    Guid ProjectId = default,
    string? PullRequestUrl = null,
    int? PullRequestNumber = null,
    string? PullRequestState = null,
    Hrm.Contracts.WorkRequests.ExternalRefInfo? ExternalRef = null,
    string? Source = null,
    Guid? ScheduleId = null,
    Guid? ScheduleRunId = null
);

public sealed record AgentRunDto(
    Guid Id,
    string? PackageId,
    string Cli,
    string Model,
    string Tier,
    AgentRunStatus Status,
    DateTime StartedUtc,
    DateTime? EndedUtc,
    string? ResultJson,
    string? ErrorMessage,
    string? RoutingSource,
    IReadOnlyList<Hrm.Contracts.WorkRequests.PolicyViolationInfo>? PolicyViolations = null,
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

public sealed record WorkRequestResultDto(
    Guid Id,
    WorkRequestStatus Status,
    string? Summary,
    IReadOnlyList<AgentRunDto> Runs,
    string? Title = null,
    string? RepoUrl = null,
    string? Branch = null,
    string? Mode = null,
    Guid ProjectId = default,
    DateTime? PurgedUtc = null,
    string? PullRequestUrl = null,
    int? PullRequestNumber = null,
    string? PullRequestState = null,
    Hrm.Contracts.WorkRequests.ExternalRefInfo? ExternalRef = null,
    string? Source = null,
    Guid? ScheduleId = null,
    Guid? ScheduleRunId = null,
    IReadOnlyList<Hrm.Contracts.WorkRequests.CandidateRunInfo>? Candidates = null,
    IReadOnlyList<Hrm.Contracts.WorkRequests.ReviewRoundSummary>? ReviewRounds = null,
    IReadOnlyList<Hrm.Contracts.WorkRequests.RepositoryResultInfo>? Repositories = null,
    string? LinkedPullRequestState = null
);
