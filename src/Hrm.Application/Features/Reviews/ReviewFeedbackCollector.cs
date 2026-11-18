using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tasks;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Reviews;

public sealed class ReviewFeedbackCollector(
    IProjectGitHostResolver hosts,
    IProjectPolicyProvider policies,
    IOutputRedactor redactor,
    IOptions<FollowUpPolicy> options
) : IReviewFeedbackCollector
{
    /// <summary>Host Git, request cha và PR đang thu feedback.</summary>
    private sealed record Source(
        IGitHost Host,
        WorkRequest Request,
        PullRequestReviewSnapshot Pull
    );

    public async Task<CollectedReviewFeedback?> CollectAsync(
        WorkRequest request,
        CancellationToken ct,
        IReadOnlySet<string>? excluded = null
    )
    {
        var policy = options.Value;
        if (
            !policy.Enabled
            || request.ReposJson is not null
            || request.PurgedAt is not null
            || request.PullRequestNumber is not { } number
            || request.RepoUrl is null
            || request.Status != WorkRequestStatus.Completed
        )
            return null;
        var slug = GitHostPolicy.ParseGitHubRepository(request.RepoUrl).Slug;
        if (!IsBoundRepository(policy, request, slug))
            return null;
        var settings = await policies.GetEffectiveAsync(request.ProjectId, ct);
        var host = hosts.Resolve(settings.GitProvider);
        var pull = await host.ReadReviewFeedbackAsync(request.RepoUrl, number, ct);
        if (!IsOwnOpenPullRequest(policy, request, pull, slug))
            return null;
        GitHostPolicy.ValidateSource(pull.HeadBranch);
        return new(pull, await CollectItemsAsync(new(host, request, pull), excluded, ct));
    }

    private static bool IsBoundRepository(
        FollowUpPolicy policy,
        WorkRequest request,
        string slug
    ) =>
        policy.Repositories.Any(b =>
            b.TenantId == request.TenantId
            && b.ProjectId == request.ProjectId
            && GitHostPolicy
                .ParseGitHubRepository(b.RepositoryUrl)
                .Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>PR phải đang mở, do bot của HRM tạo từ nhánh <c>ai/</c> của chính repository này.</summary>
    private static bool IsOwnOpenPullRequest(
        FollowUpPolicy policy,
        WorkRequest request,
        PullRequestReviewSnapshot pull,
        string slug
    ) =>
        pull.Number == request.PullRequestNumber
        && pull.Url == request.PullRequestUrl
        && pull.State == "open"
        && pull.Generated
        && pull.Author.Equals(policy.BotLogin, StringComparison.OrdinalIgnoreCase)
        && pull.HeadRepository.Equals(slug, StringComparison.OrdinalIgnoreCase)
        && pull.HeadBranch.StartsWith("ai/", StringComparison.Ordinal);

    /// <summary>Lọc feedback đáng tin (người có quyền ghi hoặc check của app tin cậy), làm sạch và cắt độ dài.</summary>
    private async Task<List<ReviewFeedback>> CollectItemsAsync(
        Source source,
        IReadOnlySet<string>? excluded,
        CancellationToken ct
    )
    {
        var policy = options.Value;
        var allowed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var items = new List<ReviewFeedback>();
        foreach (var item in source.Pull.Feedback.Where(i => excluded?.Contains(i.Key) != true))
        {
            if (item.Actor.Equals(policy.BotLogin, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!await IsTrustedAsync(source, item, allowed, ct))
                continue;
            var safe = redactor.Redact(UntrustedData.Sanitize(item.Body));
            items.Add(item with { Body = safe[..Math.Min(safe.Length, policy.MaxTextChars)] });
            if (items.Count >= policy.MaxItems)
                break;
        }
        return items;
    }

    private async Task<bool> IsTrustedAsync(
        Source source,
        ReviewFeedback item,
        Dictionary<string, bool> allowed,
        CancellationToken ct
    )
    {
        if (item.Kind == "check")
            return options.Value.TrustedCheckApps.Contains(
                    item.App ?? "",
                    StringComparer.OrdinalIgnoreCase
                )
                && item.HeadSha == source.Pull.HeadSha;
        if (!allowed.TryGetValue(item.Actor, out var canWrite))
            allowed[item.Actor] = canWrite = await source.Host.CanWriteReviewAsync(
                source.Request.RepoUrl!,
                item.Actor,
                ct
            );
        return canWrite;
    }
}
