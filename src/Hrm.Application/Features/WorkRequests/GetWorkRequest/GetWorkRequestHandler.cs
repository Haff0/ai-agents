using Hrm.Application.Abstractions;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.WorkRequests.GetWorkRequest;

public sealed class GetWorkRequestHandler
{
    private readonly IWorkRepository _repo;

    public GetWorkRequestHandler(IWorkRepository repo) => _repo = repo;

    public async Task<WorkRequestDto?> HandleAsync(Guid id, CancellationToken ct)
    {
        var w = await _repo.GetAsync(id, ct);
        return w is null
            ? null
            : new WorkRequestDto(
                w.Id,
                w.Title,
                w.Status,
                w.Summary,
                w.UpdatedUtc,
                w.ProjectId,
                w.PullRequestUrl,
                w.PullRequestNumber,
                w.PullRequestState,
                ExternalRef(w),
                w.Source,
                w.ScheduleId,
                w.ScheduleRunId
            );
    }

    private static Hrm.Contracts.WorkRequests.ExternalRefInfo? ExternalRef(
        Hrm.Domain.Tasks.WorkRequest work
    ) =>
        work.ExternalRef is { } reference
            ? new(reference.System, reference.Key, reference.Url)
            : null;

    public static Hrm.Contracts.WorkRequests.CandidateRunInfo CandidateInfo(
        Hrm.Domain.Tasks.CandidateRun c
    ) =>
        new(
            c.Id,
            c.GroupId,
            c.PackageId,
            c.Index,
            c.Cli,
            c.Model,
            c.Verdict,
            c.Reason,
            c.ScoreJson is null
                ? null
                : System.Text.Json.JsonSerializer.Deserialize<Hrm.Contracts.WorkRequests.CandidateScoreInfo>(
                    c.ScoreJson
                ),
            c.CostUsd,
            c.StartedUtc,
            c.EndedUtc
        );

    public static Hrm.Contracts.WorkRequests.ReviewRoundSummary ReviewInfo(
        Hrm.Domain.Tasks.ReviewRound r
    ) =>
        new(
            r.Id,
            r.Index,
            r.TriggerKind,
            r.State.ToString(),
            r.Outcome,
            r.HeadSha,
            r.CommitSha,
            r.BudgetUsd,
            r.CostUsd,
            r.SnapshotHash,
            r.ApprovedBy,
            r.ApprovalExpiresUtc,
            r.CreatedUtc,
            r.UpdatedUtc
        );

    public async Task<WorkRequestResultDto?> HandleResultAsync(Guid id, CancellationToken ct)
    {
        var w = await _repo.GetAsync(id, ct);
        if (w is null)
            return null;

        var repositories = await _repo.GetRepositoriesAsync(id, ct);
        var linked = LinkedPullRequests(w, repositories);
        var runs = await _repo.GetRunsAsync(id, ct);
        var repairs = await _repo.GetRepairAttemptsAsync(id, ct);
        var candidates = await _repo.GetCandidatesAsync(id, ct);
        var reviews = await _repo.GetReviewRoundsAsync(id, ct);
        var dtos = runs.Select(r => RunDto(r, repairs)).ToList();
        return new WorkRequestResultDto(
            w.Id,
            w.Status,
            w.Summary,
            dtos,
            w.Title,
            w.RepoUrl,
            w.Branch,
            w.Mode,
            w.ProjectId,
            w.PurgedAt,
            w.PullRequestUrl,
            w.PullRequestNumber,
            w.PullRequestState,
            ExternalRef(w),
            w.Source,
            w.ScheduleId,
            w.ScheduleRunId,
            candidates.Select(CandidateInfo).ToArray(),
            reviews.Select(ReviewInfo).ToArray(),
            repositories.Select(RepositoryInfo).ToArray(),
            linked?.State
        );
    }

    private static Hrm.Domain.Repositories.LinkedPullRequestSet? LinkedPullRequests(
        WorkRequest w,
        IReadOnlyList<Hrm.Domain.Repositories.WorkRequestRepo> repositories
    ) =>
        w.ReposJson is null
            ? null
            : new Hrm.Domain.Repositories.LinkedPullRequestSet(
                w.Id,
                repositories
                    .Where(r => r.PullRequestNumber != null)
                    .Select(r => new Hrm.Domain.Repositories.LinkedPullRequest(
                        r.Alias,
                        r.RepoUrl,
                        r.PullRequestUrl!,
                        r.PullRequestNumber!.Value,
                        r.PullRequestState ?? "open"
                    ))
                    .ToArray(),
                w.Mode == WorkRequestModes.Analyze
                    ? 0
                    : repositories.Count(r => r.Role != "readonly")
            );

    private static AgentRunDto RunDto(AgentRun r, IReadOnlyList<RepairAttempt> repairs) =>
        new(
            r.Id,
            r.PackageId,
            r.Cli,
            r.Model,
            r.Tier,
            r.Status,
            r.StartedUtc,
            r.EndedUtc,
            r.ResultJson,
            r.ErrorMessage,
            r.RoutingSource,
            r.PolicyViolationsJson is null
                ? Array.Empty<Hrm.Contracts.WorkRequests.PolicyViolationInfo>()
                : System.Text.Json.JsonSerializer.Deserialize<Hrm.Contracts.WorkRequests.PolicyViolationInfo[]>(
                    r.PolicyViolationsJson
                ),
            r.PromptTemplateId,
            r.PromptTemplateVersion,
            r.FailureKind,
            r.RetryAfterUtc,
            r.RepairSummaryJson is null
                ? null
                : System.Text.Json.JsonSerializer.Deserialize<Hrm.Contracts.WorkRequests.RepairSummaryInfo>(
                    r.RepairSummaryJson
                ),
            repairs.Where(a => a.ParentRunId == r.Id).Select(RepairInfo).ToArray(),
            r.ReviewRoundId,
            r.RunKind,
            r.RepoAlias
        );

    private static Hrm.Contracts.WorkRequests.RepairAttemptInfo RepairInfo(RepairAttempt a) =>
        new(
            a.Id,
            a.Index,
            a.InvocationRunId,
            a.Outcome,
            a.FailureSignature,
            a.Summary,
            a.Tokens,
            a.CostUsd,
            a.Cli,
            a.Model,
            a.Tier,
            a.StartedUtc,
            a.EndedUtc
        );

    private static Hrm.Contracts.WorkRequests.RepositoryResultInfo RepositoryInfo(
        Hrm.Domain.Repositories.WorkRequestRepo r
    ) =>
        new(
            r.Alias,
            r.RepoUrl,
            r.BaseBranch,
            r.Role,
            System.Text.Json.JsonSerializer.Deserialize<string[]>(r.DependsOnJson) ?? [],
            r.State,
            r.BaseCommit,
            r.CommitSha,
            r.PullRequestUrl,
            r.PullRequestNumber,
            r.PullRequestState
        );
}
