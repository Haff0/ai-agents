using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Indexing;
using Hrm.Infrastructure.Security;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.GitHost;

/// <summary>
/// GitHub draft PR publisher. Pushes only allowlisted branches using existing Git credentials (SSH/credential helper),
/// never embeds API tokens in a URL, a command line, or diagnostic output.
/// </summary>
public sealed partial class GitHubHost : IGitHost
{
    private readonly HttpClient _http;
    private readonly WorkspaceOptions _workspace;
    private readonly string? _token;
    private readonly ISecretScanner _scanner;
    private readonly string _reviewBotLogin;

    public GitHubHost(
        HttpClient http,
        IConfiguration configuration,
        IOptions<WorkspaceOptions> workspace,
        ISecretScanner? scanner = null
    )
    {
        _http = http;
        _reviewBotLogin = configuration["ReviewFollowUp:BotLogin"] ?? "";
        _http.BaseAddress ??= new Uri("https://api.github.com/");
        _workspace = workspace.Value;
        _scanner = scanner ?? new RegexSecretScanner(Options.Create(new SecretScanOptions()));
        _token =
            configuration["GIT_HOST_GITHUB_TOKEN"]
            ?? configuration["GitHost:GitHub:Token"]
            ?? configuration["GITHUB_TOKEN"];
    }

    public async Task<PullRequestInfo> PublishAsync(GitPublishRequest request, CancellationToken ct)
    {
        GitHostPolicy.ValidatePublish(request);
        if (string.IsNullOrWhiteSpace(_token))
            throw new InvalidOperationException("GitHub API token is not configured.");

        var repository = GitHostPolicy.ParseGitHubRepository(request.RepositoryUrl);
        var path = RequireInsideWorkspace(request.LocalRepositoryPath);
        await EnsureOriginMatchesAsync(path, repository, ct).ConfigureAwait(false);
        await EnsureSourceBranchExistsAsync(path, request, ct).ConfigureAwait(false);
        await EnsureDiffAllowedAsync(path, request, ct).ConfigureAwait(false);
        await PushSourceBranchAsync(path, request, ct).ConfigureAwait(false);

        var prefix = $"repos/{repository.Owner}/{repository.Name}";
        var pr = await UpsertPullRequestAsync(prefix, repository, request, ct)
            .ConfigureAwait(false);
        var prNumber = pr.GetProperty("number").GetInt32();
        using var labeled = await SendAsync(
                HttpMethod.Post,
                $"{prefix}/issues/{prNumber}/labels",
                request.Scheduled
                    ? new[] { "ai-generated", "scheduled" }
                    : new[] { "ai-generated" },
                ct
            )
            .ConfigureAwait(false);
        return new PullRequestInfo(
            pr.GetProperty("html_url").GetString()
                ?? throw new InvalidOperationException("Missing PR URL."),
            prNumber,
            pr.GetProperty("state").GetString() ?? "open",
            pr.TryGetProperty("draft", out var draft) && draft.GetBoolean()
        );
    }

    /// <summary>Repository cục bộ phải nằm trong gốc workspace đã cấu hình.</summary>
    private string RequireInsideWorkspace(string localRepositoryPath)
    {
        var path = Path.GetFullPath(localRepositoryPath);
        var root = Path.GetFullPath(_workspace.RootPath);
        if (
            !path.StartsWith(
                root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal
            )
        )
            throw new InvalidOperationException(
                "Repository must be inside the configured workspace root."
            );
        return path;
    }

    private async Task EnsureOriginMatchesAsync(
        string path,
        GitHubRepository repository,
        CancellationToken ct
    )
    {
        var remote = await Git(path, ct, "remote", "get-url", "origin").ConfigureAwait(false);
        if (!remote.Ok)
            throw new InvalidOperationException("Repository has no origin remote.");
        GitHubRepository actual;
        try
        {
            actual = GitHostPolicy.ParseGitHubRepository(remote.StdOut.Trim());
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("Origin must be a credential-free GitHub remote.");
        }
        if (!string.Equals(actual.Slug, repository.Slug, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Origin remote does not match requested repository."
            );
    }

    private async Task EnsureSourceBranchExistsAsync(
        string path,
        GitPublishRequest request,
        CancellationToken ct
    )
    {
        var branch = await Git(
                path,
                ct,
                "show-ref",
                "--verify",
                "--quiet",
                $"refs/heads/{request.SourceBranch}"
            )
            .ConfigureAwait(false);
        if (!branch.Ok)
            throw new InvalidOperationException("Source branch does not exist locally.");
    }

    /// <summary>Fail closed when the base ref is unavailable. Scan the added diff; never expose its contents in logs.</summary>
    private async Task EnsureDiffAllowedAsync(
        string path,
        GitPublishRequest request,
        CancellationToken ct
    )
    {
        var diff = await Git(
                path,
                ct,
                "diff",
                "--no-ext-diff",
                "--no-color",
                "--unified=0",
                $"refs/remotes/origin/{request.TargetBranch}...refs/heads/{request.SourceBranch}"
            )
            .ConfigureAwait(false);
        if (!diff.Ok)
            throw new InvalidOperationException("Cannot compare source with remote target.");
        if (diff.StdOut.Length > 8_000_000 || _scanner.ScanDiff(diff.StdOut).Count > 0)
            throw new InvalidOperationException(
                "Push blocked by diff size or secret scanning policy."
            );
    }

    /// <summary>No --force, no destination other than the validated source branch.</summary>
    private async Task PushSourceBranchAsync(
        string path,
        GitPublishRequest request,
        CancellationToken ct
    )
    {
        var push = await Git(
                path,
                ct,
                "push",
                "--porcelain",
                "origin",
                $"refs/heads/{request.SourceBranch}:refs/heads/{request.SourceBranch}"
            )
            .ConfigureAwait(false);
        if (!push.Ok)
            throw new InvalidOperationException(
                "Git push failed. Check branch permissions and credentials."
            );
    }

    /// <summary>Cập nhật PR đang mở cùng head/base nếu có, nếu không thì tạo draft PR mới; trả JSON của PR.</summary>
    private async Task<JsonElement> UpsertPullRequestAsync(
        string prefix,
        GitHubRepository repository,
        GitPublishRequest request,
        CancellationToken ct
    )
    {
        var head = Uri.EscapeDataString($"{repository.Owner}:{request.SourceBranch}");
        var baseBranch = Uri.EscapeDataString(request.TargetBranch);
        using var existing = await SendAsync(
                HttpMethod.Get,
                $"{prefix}/pulls?state=open&head={head}&base={baseBranch}",
                null,
                ct
            )
            .ConfigureAwait(false);
        var prs = existing.RootElement;
        if (prs.GetArrayLength() > 0)
        {
            var number = prs[0].GetProperty("number").GetInt32();
            using var updated = await SendAsync(
                    HttpMethod.Patch,
                    $"{prefix}/pulls/{number}",
                    new { title = request.Title, body = request.Body },
                    ct
                )
                .ConfigureAwait(false);
            return updated.RootElement.Clone();
        }

        var createPayload = new
        {
            title = request.Title,
            body = request.Body,
            head = request.SourceBranch,
            @base = request.TargetBranch,
            draft = true,
            maintainer_can_modify = false,
        };
        using var created = await SendAsync(HttpMethod.Post, $"{prefix}/pulls", createPayload, ct)
            .ConfigureAwait(false);
        return created.RootElement.Clone();
    }

    public async Task<string> GetPullRequestStateAsync(
        string repositoryUrl,
        int number,
        CancellationToken ct
    )
    {
        if (number <= 0)
            throw new ArgumentOutOfRangeException(nameof(number));
        var repository = GitHostPolicy.ParseGitHubRepository(repositoryUrl);
        using var pr = await SendAsync(
                HttpMethod.Get,
                $"repos/{repository.Slug}/pulls/{number}",
                null,
                ct
            )
            .ConfigureAwait(false);
        var element = pr.RootElement;
        if (
            element.TryGetProperty("merged_at", out var merged)
            && merged.ValueKind != JsonValueKind.Null
        )
            return "merged";
        var state = element.GetProperty("state").GetString() ?? "unknown";
        if (state != "open")
            return state;
        var reviews = await ReviewPages($"repos/{repository.Slug}/pulls/{number}/reviews", ct);
        return await HasChangesRequestedAsync(repositoryUrl, reviews, ct)
            ? "changes_requested"
            : "open";
    }

    public async Task AddCommentAsync(
        string repositoryUrl,
        int number,
        string comment,
        CancellationToken ct
    )
    {
        if (number <= 0)
            throw new ArgumentOutOfRangeException(nameof(number));
        if (string.IsNullOrWhiteSpace(comment))
            throw new ArgumentException("Comment is required.", nameof(comment));
        var repository = GitHostPolicy.ParseGitHubRepository(repositoryUrl);
        using var response = await SendAsync(
                HttpMethod.Post,
                $"repos/{repository.Slug}/issues/{number}/comments",
                new { body = comment },
                ct
            )
            .ConfigureAwait(false);
    }

    private Task<GitResult> Git(string path, CancellationToken ct, params string[] args) =>
        GitRunner.RunAsync(_workspace.GitExecutable, path, args, ct, _workspace.GitTimeoutSeconds);

    private async Task<JsonDocument> SendAsync(
        HttpMethod method,
        string url,
        object? data,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(_token))
            throw new InvalidOperationException("GitHub API token is not configured.");
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            GitHubApiHeaders.Apply(request, _token, "Hrm-GitHost/1.0");
            if (data is not null)
                request.Content = JsonContent.Create(data);
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (
                (
                    response.StatusCode
                    is HttpStatusCode.TooManyRequests
                        or HttpStatusCode.BadGateway
                        or HttpStatusCode.ServiceUnavailable
                )
                && attempt < 2
            )
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300 * (attempt + 1)), ct)
                    .ConfigureAwait(false);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"GitHub API request failed (HTTP {(int)response.StatusCode})."
                );
            await using var stream = await response
                .Content.ReadAsStreamAsync(ct)
                .ConfigureAwait(false);
            return await JsonDocument
                .ParseAsync(stream, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        throw new InvalidOperationException("GitHub API retry limit exceeded.");
    }
}
