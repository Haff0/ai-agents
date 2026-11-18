using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Domain.Repositories;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.MultiRepo;

public sealed class RepoTargetResolver(IOptions<MultiRepoPolicy> options)
{
    /// <summary>Tenant/project đang xét cùng chính sách multi-repo (allowlist repo theo tenant/project).</summary>
    private sealed record Scope(Guid Tenant, Guid Project, MultiRepoPolicy Policy);

    public IReadOnlyList<RepoTarget> Resolve(
        Guid tenant,
        Guid project,
        IReadOnlyList<RepoTarget>? repos,
        string? legacyUrl,
        string? legacyBranch
    )
    {
        if (repos is null)
            return legacyUrl is null
                ? []
                : [new("main", legacyUrl, legacyBranch ?? "main", "primary", [])];
        var policy = options.Value;
        policy.Validate();
        if (!policy.Enabled)
            throw new MultiRepoException("Multi-repository requests are disabled.");
        if (legacyUrl is not null || legacyBranch is not null)
            throw new MultiRepoException("Use repos or legacy repoUrl/branch, not both.");
        if (
            repos.Count is < 1 or > 5
            || repos.Any(r => r is null)
            || repos.Count(r => r.Role == "primary") != 1
        )
            throw new MultiRepoException("Declare 1..5 repositories and exactly one primary.");

        var scope = new Scope(tenant, project, policy);
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in repos)
            ValidateRepo(repo, scope, aliases, urls);
        return OrderByDependencies(repos, scope);
    }

    private static void ValidateRepo(
        RepoTarget repo,
        Scope scope,
        HashSet<string> aliases,
        HashSet<string> urls
    )
    {
        if (
            repo is null
            || repo.Alias is null
            || !Regex.IsMatch(repo.Alias, "^[a-z][a-z0-9-]{0,31}$")
            || !aliases.Add(repo.Alias)
            || repo.Role is not ("primary" or "dependent" or "readonly")
        )
            throw new MultiRepoException("Invalid or duplicate alias/role.");
        GitHostPolicy.ValidateTarget(repo.BaseBranch);
        var slug = GitHostPolicy.ParseGitHubRepository(repo.RepoUrl).Slug;
        if (!urls.Add(slug) || !InAllowlist(scope, slug))
            throw new MultiRepoException(
                "Repository is duplicated or outside the project allowlist."
            );
        if (!repo.RepoUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            throw new MultiRepoException(
                "Multi-repository targets require credential-free HTTPS GitHub URLs."
            );
    }

    private static bool InAllowlist(Scope scope, string slug) =>
        scope.Policy.Repositories.Any(b =>
            b.TenantId == scope.Tenant
            && b.ProjectId == scope.Project
            && GitHostPolicy
                .ParseGitHubRepository(b.RepoUrl)
                .Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>Thứ tự topo theo <c>DependsOn</c> (phụ thuộc đứng trước), URL thay bằng URL chuẩn trong allowlist; vòng/khai báo sai thì ném lỗi.</summary>
    private static List<RepoTarget> OrderByDependencies(
        IReadOnlyList<RepoTarget> repos,
        Scope scope
    )
    {
        var ordered = new List<RepoTarget>();
        var visiting = new HashSet<string>();
        foreach (var repo in repos)
            Visit(repo);
        return ordered;

        void Visit(RepoTarget repo)
        {
            if (ordered.Any(r => r.Alias == repo.Alias))
                return;
            if (!visiting.Add(repo.Alias))
                throw new MultiRepoException("Repository dependency cycle.");
            if (
                (repo.DependsOn?.Count ?? 0) > 4
                || (repo.DependsOn ?? []).Distinct().Count() != (repo.DependsOn?.Count ?? 0)
            )
                throw new MultiRepoException("Invalid dependency list.");
            foreach (var name in repo.DependsOn ?? [])
                Visit(
                    repos.SingleOrDefault(r => r.Alias == name)
                        ?? throw new MultiRepoException("Unknown repository dependency.")
                );
            visiting.Remove(repo.Alias);
            ordered.Add(
                repo with
                {
                    RepoUrl = CanonicalUrl(scope, repo),
                    DependsOn = repo.DependsOn?.ToArray() ?? [],
                }
            );
        }
    }

    private static string CanonicalUrl(Scope scope, RepoTarget repo)
    {
        var slug = GitHostPolicy.ParseGitHubRepository(repo.RepoUrl).Slug;
        return scope
            .Policy.Repositories.Single(b =>
                b.TenantId == scope.Tenant
                && b.ProjectId == scope.Project
                && GitHostPolicy
                    .ParseGitHubRepository(b.RepoUrl)
                    .Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)
            )
            .RepoUrl;
    }
}
