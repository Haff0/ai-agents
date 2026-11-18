using System.Text.RegularExpressions;

namespace Hrm.Application.Abstractions.GitHost;

/// <summary>Publish an accepted, verified integration branch as a draft PR. Never merge it.</summary>
public interface IGitHost
{
    Task EnsureRepositoryAccessAsync(string repoUrl, bool write, CancellationToken ct) =>
        throw new InvalidOperationException("Repository access checks are unavailable.");
    Task UpdateLinkedPullRequestsAsync(
        string repoUrl,
        int number,
        string body,
        CancellationToken ct
    ) => throw new InvalidOperationException("Linked PR updates are unavailable.");
    Task<PullRequestInfo> PublishAsync(GitPublishRequest request, CancellationToken ct);
    Task<string> GetPullRequestStateAsync(string repositoryUrl, int number, CancellationToken ct);
    Task AddCommentAsync(string repositoryUrl, int number, string comment, CancellationToken ct);
    Task<Hrm.Application.Abstractions.Reviews.PullRequestReviewSnapshot> ReadReviewFeedbackAsync(
        string repositoryUrl,
        int number,
        CancellationToken ct
    ) => throw new InvalidOperationException("Review feedback is unsupported by this host.");
    Task<bool> CanWriteReviewAsync(string repositoryUrl, string actor, CancellationToken ct) =>
        throw new InvalidOperationException("Review permissions are unsupported by this host.");
    Task ReplyToReviewAsync(
        string repositoryUrl,
        int number,
        Hrm.Application.Abstractions.Reviews.ReviewFeedback feedback,
        string body,
        string marker,
        CancellationToken ct
    ) => throw new InvalidOperationException("Review replies are unsupported by this host.");
    Task RequestReviewAgainAsync(
        string repositoryUrl,
        int number,
        IReadOnlyList<string> reviewers,
        CancellationToken ct
    ) => throw new InvalidOperationException("Re-review is unsupported by this host.");
    Task UpdateReviewBranchAsync(
        Hrm.Application.Abstractions.Reviews.ReviewBranchUpdate request,
        CancellationToken ct
    ) => throw new InvalidOperationException("Review branch updates are unsupported by this host.");
}

public sealed record GitPublishRequest(
    string RepositoryUrl,
    string LocalRepositoryPath,
    string SourceBranch,
    string TargetBranch,
    string Title,
    string Body,
    bool Scheduled = false
);

public sealed record PullRequestInfo(string Url, int Number, string State, bool Draft);

public sealed record GitHubRepository(string Owner, string Name)
{
    public string Slug => $"{Owner}/{Name}";
}

/// <summary>Strict allowlist: the host can push only ai/* or integration/*, never protected base branches.</summary>
public static class GitHostPolicy
{
    private static readonly Regex Ai = new(
        @"^ai/[a-z0-9][a-z0-9._-]*/[a-z0-9][a-z0-9._-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex Integration = new(
        @"^integration/[a-z0-9][a-z0-9._-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex Target = new(
        @"^[a-zA-Z0-9][a-zA-Z0-9._/-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex RepoPart = new(
        @"^[a-zA-Z0-9][a-zA-Z0-9._-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    public static void ValidateSource(string branch)
    {
        if (
            string.IsNullOrWhiteSpace(branch)
            || (!Ai.IsMatch(branch) && !Integration.IsMatch(branch))
            || IsUnsafe(branch)
        )
            throw new ArgumentException(
                "Source branch must be ai/<plan>/<package> or integration/<plan>.",
                nameof(branch)
            );
    }

    public static void ValidateTarget(string branch)
    {
        if (string.IsNullOrWhiteSpace(branch) || !Target.IsMatch(branch) || IsUnsafe(branch))
            throw new ArgumentException("Invalid pull-request target branch.", nameof(branch));
    }

    private static bool IsUnsafe(string branch) =>
        branch.Contains("..", StringComparison.Ordinal)
        || branch.Contains("@{", StringComparison.Ordinal)
        || branch.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)
        || branch.Split('/').Any(part => part.StartsWith('.') || part.EndsWith('.'));

    public static GitHubRepository ParseGitHubRepository(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new ArgumentException("Missing GitHub repository URL.", nameof(url));

        string path;
        if (url.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase))
        {
            path = url["git@github.com:".Length..];
        }
        else if (
            Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == "ssh")
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            && (
                string.IsNullOrEmpty(uri.UserInfo) || (uri.Scheme == "ssh" && uri.UserInfo == "git")
            )
        )
        {
            path = uri.AbsolutePath.TrimStart('/');
        }
        else
        {
            throw new ArgumentException(
                "Only credential-free GitHub HTTPS/SSH remotes are permitted.",
                nameof(url)
            );
        }

        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            path = path[..^4];
        var parts = path.Split('/');
        if (parts.Length != 2 || parts.Any(part => !RepoPart.IsMatch(part) || part is "." or ".."))
            throw new ArgumentException("Invalid GitHub owner/repository path.", nameof(url));
        return new GitHubRepository(parts[0], parts[1]);
    }

    public static void ValidatePublish(GitPublishRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSource(request.SourceBranch);
        ValidateTarget(request.TargetBranch);
        ParseGitHubRepository(request.RepositoryUrl);
        if (string.IsNullOrWhiteSpace(request.LocalRepositoryPath))
            throw new ArgumentException("Missing local repository path.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Body))
            throw new ArgumentException("PR title and body are required.", nameof(request));
    }
}
