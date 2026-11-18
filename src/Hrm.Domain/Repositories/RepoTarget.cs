namespace Hrm.Domain.Repositories;

public sealed record RepoTarget(
    string Alias,
    string RepoUrl,
    string BaseBranch = "main",
    string Role = "dependent",
    IReadOnlyList<string>? DependsOn = null
);

public sealed record LinkedPullRequest(
    string Alias,
    string RepoUrl,
    string Url,
    int Number,
    string State
);

public sealed record LinkedPullRequestSet(
    Guid WorkRequestId,
    IReadOnlyList<LinkedPullRequest> PullRequests,
    int Expected
)
{
    public string State =>
        Expected == 0 ? "NoPullRequests"
        : PullRequests.Count < Expected ? "Incomplete"
        : PullRequests.All(p => p.State == "merged") ? "Merged"
        : PullRequests.Any(p => p.State == "merged") ? "PartiallyMerged"
        : PullRequests.Any(p => p.State == "closed") ? "PartiallyClosed"
        : "AllOpen";
}
