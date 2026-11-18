using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.GitHost;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Reviews;

[Collection("WorkspaceLifecycle")]
public sealed class ReviewGitHubTests
{
    private const string Sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private static string Pr(string sha = Sha) =>
        JsonSerializer.Serialize(
            new
            {
                state = "open",
                merged_at = (string?)null,
                html_url = ReviewTestRig.Url + "/pull/12",
                user = new { login = "hrm-bot" },
                labels = new[] { new { name = "ai-generated" } },
                head = new
                {
                    sha,
                    @ref = ReviewTestRig.Branch,
                    repo = new { full_name = "owner/repo" },
                },
                @base = new { @ref = "main" },
            }
        );

    [Fact]
    public async Task Feedback_uses_only_official_bounded_API_and_current_writer_review_state()
    {
        var api = new Api(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/pulls/12"))
                return Pr();
            if (path.EndsWith("/pulls/12/reviews"))
                return """[{"id":1,"state":"CHANGES_REQUESTED","body":"Please fix","user":{"login":"alice","type":"User"}},{"id":2,"state":"COMMENTED","body":"additional context","user":{"login":"alice","type":"User"}}]""";
            if (path.Contains("/permission"))
                return """{"permission":"write"}""";
            if (path.EndsWith("/check-runs"))
                return """{"check_runs":[{"id":3,"head_sha":"SHA","conclusion":"failure","name":"tests","details_url":"https://untrusted.invalid/log","output":{"title":"failed","summary":"assertion mismatch"},"app":{"slug":"github-actions"}}]}""".Replace(
                    "SHA",
                    Sha
                );
            return "[]";
        });
        var host = Host(api);
        var result = await host.ReadReviewFeedbackAsync(ReviewTestRig.Url, 12, default);
        Assert.True(result.ChangesRequested);
        Assert.Equal(3, result.Feedback.Count);
        Assert.Contains("assertion mismatch", result.Feedback.Single(f => f.Kind == "check").Body);
        Assert.Equal(
            "changes_requested",
            await host.GetPullRequestStateAsync(ReviewTestRig.Url, 12, default)
        );
        Assert.All(api.Requests, r => Assert.Equal("api.github.com", r.Uri.Host));
        Assert.DoesNotContain(api.Requests, r => r.Uri.AbsoluteUri.Contains("untrusted.invalid"));
    }

    [Fact]
    public async Task Replies_reuse_inline_root_and_marker_from_same_bot_without_duplicate_POST()
    {
        var posted = false;
        const string marker = "<!-- hrm-review:test -->";
        var api = new Api(req =>
        {
            if (req.Method == HttpMethod.Post)
            {
                posted = true;
                return "{\"id\":44}";
            }
            return posted
                ? JsonSerializer.Serialize(
                    new[] { new { body = "done\n" + marker, user = new { login = "hrm-bot" } } }
                )
                : "[]";
        });
        var host = Host(api);
        var feedback = new ReviewFeedback(
            "inline:10",
            10,
            "inline",
            "alice",
            "Please fix",
            ReplyTo: 9
        );
        await host.ReplyToReviewAsync(
            ReviewTestRig.Url,
            12,
            feedback,
            "Addressed",
            marker,
            default
        );
        await host.ReplyToReviewAsync(
            ReviewTestRig.Url,
            12,
            feedback,
            "Addressed",
            marker,
            default
        );
        var post = Assert.Single(api.Requests.Where(r => r.Method == HttpMethod.Post));
        Assert.EndsWith("/comments/9/replies", post.Uri.AbsolutePath);
        using var postedBody = JsonDocument.Parse(post.Body);
        Assert.Contains(marker, postedBody.RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public async Task Marker_in_another_authors_comment_cannot_suppress_the_reply()
    {
        const string marker = "<!-- hrm-review:test -->";
        var api = new Api(req =>
            req.Method == HttpMethod.Get
                ? JsonSerializer.Serialize(
                    new[] { new { body = marker, user = new { login = "attacker" } } }
                )
                : "{\"id\":44}"
        );
        await Host(api)
            .ReplyToReviewAsync(
                ReviewTestRig.Url,
                12,
                new("comment:1", 1, "comment", "alice", "Please fix"),
                "Addressed",
                marker,
                default
            );
        Assert.Single(api.Requests.Where(r => r.Method == HttpMethod.Post));
    }

    [Fact]
    public async Task Re_request_only_posts_missing_current_writers_and_404_permission_is_denied()
    {
        var posted = false;
        var api = new Api(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Post)
            {
                posted = true;
                return "{}";
            }
            if (path.EndsWith("/requested_reviewers"))
                return posted
                    ? """{"users":[{"login":"already"},{"login":"alice"}]}"""
                    : """{"users":[{"login":"already"}]}""";
            return path.Contains("/outside/") ? "404" : """{"permission":"write"}""";
        });
        var host = Host(api);
        await host.RequestReviewAgainAsync(
            ReviewTestRig.Url,
            12,
            ["already", "alice", "outside"],
            default
        );
        await host.RequestReviewAgainAsync(
            ReviewTestRig.Url,
            12,
            ["already", "alice", "outside"],
            default
        );
        var body = Assert.Single(api.Requests.Where(r => r.Method == HttpMethod.Post)).Body;
        Assert.Contains("alice", body);
        Assert.DoesNotContain("outside", body);
    }

    [Fact]
    public async Task Oversized_response_and_unbounded_history_fail_closed()
    {
        var large = new Api(_ => new string('x', 2 * 1024 * 1024 + 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Host(large).ReadReviewFeedbackAsync(ReviewTestRig.Url, 12, default)
        );
        var pages = new Api(r =>
            r.RequestUri!.AbsolutePath.EndsWith("/pulls/12")
                ? Pr()
                : "[" + string.Join(',', Enumerable.Repeat("{}", 100)) + "]"
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Host(pages).ReadReviewFeedbackAsync(ReviewTestRig.Url, 12, default)
        );
        Assert.Equal(6, pages.Requests.Count);
    }

    [Fact]
    public async Task Real_git_adapter_appends_same_branch_once_and_reconciles_without_force_or_PR_creation()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var temp = new TempDir();
        var remote = temp.Sub("remote");
        var head = GitTestHelper.CreateRepo(remote);
        GitTestHelper.Git(remote, "branch", ReviewTestRig.Branch);
        var root = temp.Sub("host");
        Directory.CreateDirectory(root);
        var local = Path.Combine(root, "repo");
        GitTestHelper.Git(root, "clone", GitTestHelper.FileUrl(remote), local);
        GitTestHelper.Git(local, "checkout", "-b", ReviewTestRig.Branch, head);
        File.AppendAllText(Path.Combine(local, "src/a.cs"), "// reviewed fix\n");
        GitTestHelper.Git(local, "add", "src/a.cs");
        GitTestHelper.Git(local, "commit", "-m", "fix(review): accepted");
        var commit = GitTestHelper.Git(local, "rev-parse", "HEAD").Trim();
        var trace = temp.Sub("git-args");
        var wrapper = temp.Sub("git-test.sh");
        // Test transport maps only remote inspection; every push still executes real Git against the local fixture origin.
        File.WriteAllText(
            wrapper,
            $"""
            #!/bin/sh
            printf '%s\n' "$*" >> '{trace}'
            if [ "$1" = "remote" ]; then
                printf '%s\n' 'https://github.com/owner/repo'
            else
                exec git "$@"
            fi
            """ + "\n"
        );
        File.SetUnixFileMode(
            wrapper,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        );
        var api = new Api(_ =>
            Pr(GitTestHelper.Git(remote, "rev-parse", "refs/heads/" + ReviewTestRig.Branch).Trim())
        );
        var host = Host(api, new() { RootPath = root, GitExecutable = wrapper });
        var update = new ReviewBranchUpdate(
            ReviewTestRig.Url,
            12,
            ReviewTestRig.Branch,
            head,
            local,
            commit
        );
        await host.UpdateReviewBranchAsync(update, default);
        await host.UpdateReviewBranchAsync(update, default);
        Assert.Equal(
            commit,
            GitTestHelper.Git(remote, "rev-parse", "refs/heads/" + ReviewTestRig.Branch).Trim()
        );
        Assert.Equal(
            "1",
            GitTestHelper.Git(remote, "rev-list", "--count", head + ".." + commit).Trim()
        );
        var args = await File.ReadAllLinesAsync(trace);
        Assert.Single(args.Where(a => a.Contains(" push ")));
        Assert.DoesNotContain(args, a => a.Contains("--force"));
        Assert.All(api.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            host.UpdateReviewBranchAsync(update with { HeadBranch = "main" }, default)
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.UpdateReviewBranchAsync(
                update with
                {
                    ExpectedHeadSha = new string('b', 40),
                },
                default
            )
        );
    }

    private static GitHubHost Host(Api handler, WorkspaceOptions? workspace = null) =>
        new(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") },
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["GIT_HOST_GITHUB_TOKEN"] = "fake-test-token",
                        ["ReviewFollowUp:BotLogin"] = "hrm-bot",
                    }
                )
                .Build(),
            Options.Create(workspace ?? new())
        );

    private sealed record Call(HttpMethod Method, Uri Uri, string Body);

    private sealed class Api(Func<HttpRequestMessage, string> response) : HttpMessageHandler
    {
        public List<Call> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Requests.Add(
                new(
                    request.Method,
                    request.RequestUri!,
                    request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)
                )
            );
            var body = response(request);
            return new(body == "404" ? HttpStatusCode.NotFound : HttpStatusCode.OK)
            {
                Content = new StringContent(body == "404" ? "{}" : body),
            };
        }
    }
}
