using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.GitHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.MultiRepo;

public sealed class MultiRepoAccess(
    IOptions<MultiRepoPolicy> options,
    IHttpClientFactory clients,
    IOptions<WorkspaceOptions> workspace
) : IMultiRepoAccess
{
    public IReadOnlyList<string> CredentialVariables =>
        options.Value.Repositories.Select(b => b.TokenVariable).Distinct().ToArray();

    public RepoBinding Resolve(Guid tenant, Guid project, string repoUrl)
    {
        var policy = options.Value;
        policy.Validate();
        if (!policy.Enabled)
            throw new MultiRepoException("Multi-repository execution is disabled.");
        var slug = GitHostPolicy.ParseGitHubRepository(repoUrl).Slug;
        return policy.Repositories.SingleOrDefault(b =>
                b.TenantId == tenant
                && b.ProjectId == project
                && GitHostPolicy
                    .ParseGitHubRepository(b.RepoUrl)
                    .Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)
            ) ?? throw new MultiRepoException("Repository is outside the project allowlist.");
    }

    public IDisposable Enter(Guid tenant, Guid project, string repoUrl, bool readOnly = false)
    {
        var binding = Resolve(tenant, project, repoUrl);
        return RepositoryGitCredentials.Enter(
            Token(binding),
            GitHostPolicy.ParseGitHubRepository(repoUrl).Slug,
            options.Value.Repositories.Select(b => b.TokenVariable).Distinct().ToArray(),
            readOnly
        );
    }

    public IGitHost Host(Guid tenant, Guid project, string repoUrl)
    {
        var binding = Resolve(tenant, project, repoUrl);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["GIT_HOST_GITHUB_TOKEN"] = Token(binding) }
            )
            .Build();
        return new BoundHost(
            repoUrl,
            new GitHubHost(clients.CreateClient("multi-repo-github"), config, workspace)
        );
    }

    private static string Token(RepoBinding binding) =>
        Environment.GetEnvironmentVariable(binding.TokenVariable) is { Length: > 0 } token
            ? token
            : throw new MultiRepoException("A repository-scoped credential is not configured.");

    private sealed class BoundHost(string repo, IGitHost inner) : IGitHost
    {
        private void Check(string requested)
        {
            if (
                !GitHostPolicy
                    .ParseGitHubRepository(requested)
                    .Slug.Equals(
                        GitHostPolicy.ParseGitHubRepository(repo).Slug,
                        StringComparison.OrdinalIgnoreCase
                    )
            )
                throw new InvalidOperationException("Credential repository mismatch.");
        }

        public Task EnsureRepositoryAccessAsync(string url, bool write, CancellationToken ct)
        {
            Check(url);
            return inner.EnsureRepositoryAccessAsync(url, write, ct);
        }

        public Task<PullRequestInfo> PublishAsync(GitPublishRequest request, CancellationToken ct)
        {
            Check(request.RepositoryUrl);
            return inner.PublishAsync(request, ct);
        }

        public Task<string> GetPullRequestStateAsync(string url, int number, CancellationToken ct)
        {
            Check(url);
            return inner.GetPullRequestStateAsync(url, number, ct);
        }

        public Task AddCommentAsync(string url, int number, string text, CancellationToken ct)
        {
            Check(url);
            return inner.AddCommentAsync(url, number, text, ct);
        }

        public Task UpdateLinkedPullRequestsAsync(
            string url,
            int number,
            string body,
            CancellationToken ct
        )
        {
            Check(url);
            return inner.UpdateLinkedPullRequestsAsync(url, number, body, ct);
        }
    }
}
