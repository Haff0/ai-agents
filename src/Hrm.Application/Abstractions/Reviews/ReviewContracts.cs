using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Features.Approvals;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Abstractions.Reviews;

public sealed class FollowUpPolicy
{
    public const string SectionName = "ReviewFollowUp";
    public bool Enabled { get; set; }
    public string BotLogin { get; set; } = "";
    public int MaxRounds { get; set; } = 3;
    public decimal BudgetPerRoundUsd { get; set; } = 3;
    public int PollSeconds { get; set; } = 60;
    public int RoundTimeoutMinutes { get; set; } = 60;
    public int MaxItems { get; set; } = 100;
    public int MaxTextChars { get; set; } = 4000;
    public bool ModelClassification { get; set; } = true;
    public string? ClassifierConnection { get; set; }
    public List<string> TrustedCheckApps { get; set; } = ["github-actions"];
    public List<ReviewRepositoryBinding> Repositories { get; set; } = [];

    public void Validate()
    {
        if (
            MaxRounds is < 1 or > 3
            || BudgetPerRoundUsd <= 0
            || PollSeconds is < 10 or > 3600
            || RoundTimeoutMinutes is < 1 or > 120
            || MaxItems is < 1 or > 200
            || MaxTextChars is < 256 or > 16000
            || Enabled && (string.IsNullOrWhiteSpace(BotLogin) || Repositories.Count == 0)
            || Enabled && ModelClassification && string.IsNullOrWhiteSpace(ClassifierConnection)
        )
            throw new ArgumentException(
                "Invalid bounded review follow-up policy or missing bot/classifier configuration."
            );
        var repos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var binding in Repositories)
        {
            var slug = GitHostPolicy.ParseGitHubRepository(binding.RepositoryUrl).Slug;
            if (
                binding.TenantId == Guid.Empty
                || binding.ProjectId == Guid.Empty
                || !repos.Add(slug)
            )
                throw new ArgumentException(
                    "A review repository must map to exactly one tenant/project."
                );
        }
    }
}

public sealed record ReviewRepositoryBinding(Guid TenantId, Guid ProjectId, string RepositoryUrl);

public enum ReviewFeedbackKind
{
    Action,
    Question,
    Acknowledgement,
    NoAction,
    Unknown,
    CiFailure,
    Infrastructure,
}

public sealed record ReviewFeedback(
    string Key,
    long Id,
    string Kind,
    string Actor,
    string Body,
    string? Path = null,
    int? Line = null,
    string? HeadSha = null,
    string? Conclusion = null,
    string? App = null,
    long? ReplyTo = null
);

public sealed record ClassifiedReviewFeedback(
    ReviewFeedback Feedback,
    ReviewFeedbackKind Classification,
    string? Answer = null
);

public sealed record PullRequestReviewSnapshot(
    int Number,
    string Url,
    string State,
    string Author,
    string HeadRepository,
    string HeadBranch,
    string HeadSha,
    string BaseBranch,
    bool Generated,
    IReadOnlyList<ReviewFeedback> Feedback,
    bool ChangesRequested = false
);

public sealed record ReviewBranchUpdate(
    string RepositoryUrl,
    int Number,
    string HeadBranch,
    string ExpectedHeadSha,
    string LocalRepositoryPath,
    string CommitSha
);

public sealed record CollectedReviewFeedback(
    PullRequestReviewSnapshot PullRequest,
    IReadOnlyList<ReviewFeedback> Items
);

public interface IReviewFeedbackCollector
{
    Task<CollectedReviewFeedback?> CollectAsync(
        WorkRequest request,
        CancellationToken ct,
        IReadOnlySet<string>? excluded = null
    );
}

public interface IReviewCommentClassifier
{
    Task<ClassifiedReviewFeedback> ClassifyAsync(
        ReviewFeedback feedback,
        WorkRequest request,
        CancellationToken ct
    );
}

public interface IReviewCommentModel
{
    Task<string> ClassifyAsync(ReviewFeedback feedback, WorkRequest request, CancellationToken ct);
}

/// <summary>Host-only ambient lineage, inherited by every physical classifier/implementer/reviewer/repair invocation.</summary>
public sealed record ReviewExecutionIdentity(
    Guid TenantId,
    Guid WorkRequestId,
    Guid RoundId,
    string Kind
);

public static class ReviewExecutionContext
{
    private static readonly AsyncLocal<ReviewExecutionIdentity?> Slot = new();
    public static ReviewExecutionIdentity? Current => Slot.Value;

    public static IDisposable Enter(ReviewExecutionIdentity identity)
    {
        var previous = Slot.Value;
        Slot.Value = identity;
        return new Restore(previous);
    }

    private sealed class Restore(ReviewExecutionIdentity? previous) : IDisposable
    {
        public void Dispose() => Slot.Value = previous;
    }
}
