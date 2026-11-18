using Hrm.Application.Abstractions.GitHost;

namespace Hrm.Infrastructure.GitHost;

public sealed partial class GitHubHost
{
    public async Task EnsureRepositoryAccessAsync(string repoUrl, bool write, CancellationToken ct)
    {
        var slug = GitHostPolicy.ParseGitHubRepository(repoUrl).Slug;
        using var document = await ReviewSend(HttpMethod.Get, "repos/" + slug, null, ct);
        var repo = document!.RootElement;
        if (
            !repo.TryGetProperty("permissions", out var permission)
            || !permission.TryGetProperty(write ? "push" : "pull", out var allowed)
            || !allowed.GetBoolean()
        )
            throw new InvalidOperationException("The repository credential lacks required access.");
    }

    public async Task UpdateLinkedPullRequestsAsync(
        string repoUrl,
        int number,
        string body,
        CancellationToken ct
    )
    {
        if (body.Length > 16000)
            throw new InvalidOperationException("Linked PR description exceeds limits.");
        var prefix = ReviewPrefix(repoUrl, number);
        using var updated = await ReviewSend(
            HttpMethod.Patch,
            $"{prefix}/pulls/{number}",
            new { body },
            ct
        );
        using var labelled = await ReviewSend(
            HttpMethod.Post,
            $"{prefix}/issues/{number}/labels",
            new[] { "ai-generated", "ai-multi-repo" },
            ct
        );
    }
}
