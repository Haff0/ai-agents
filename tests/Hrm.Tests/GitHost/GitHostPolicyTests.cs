using System.Net;
using System.Net.Http;
using System.Text;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Dispatch;
using Hrm.Infrastructure.GitHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.GitHost;

public sealed class GitHostPolicyTests
{
    [Theory]
    [InlineData("main")]
    [InlineData("master")]
    [InlineData("develop")]
    [InlineData("ai/only-one-segment")]
    [InlineData("ai/a/../main")]
    [InlineData("ai/a/.hidden")]
    [InlineData("ai/a/file.lock")]
    [InlineData("integration/../main")]
    [InlineData("integration/011/more")]
    [InlineData("AI/a/b")]
    [InlineData("ai/a/b:refs/heads/main")]
    public void SourceBranch_RejectsUnsafeNames(string name) =>
        Assert.Throws<ArgumentException>(() => GitHostPolicy.ValidateSource(name));

    [Theory]
    [InlineData("ai/011/package-1")]
    [InlineData("ai/plan.1/update_2")]
    [InlineData("integration/011")]
    public void SourceBranch_AllowsOnlyManagedNamespaces(string name) =>
        GitHostPolicy.ValidateSource(name);

    [Theory]
    [InlineData("../main")]
    [InlineData("feature/../main")]
    [InlineData("main.lock")]
    [InlineData("refs/heads/@{main}")]
    public void TargetBranch_RejectsUnsafeNames(string name) =>
        Assert.Throws<ArgumentException>(() => GitHostPolicy.ValidateTarget(name));

    [Theory]
    [InlineData("https://github.com/owner/repo.git", "owner/repo")]
    [InlineData("git@github.com:owner/repo.git", "owner/repo")]
    [InlineData("ssh://git@github.com/owner/repo", "owner/repo")]
    public void RepoUrl_ParsesSafeRemotes(string remote, string slug) =>
        Assert.Equal(slug, GitHostPolicy.ParseGitHubRepository(remote).Slug);

    [Theory]
    [InlineData("https://username:token@github.com/owner/repo")]
    [InlineData("https://github.com/owner/repo/extra")]
    [InlineData("file:///tmp/repo")]
    [InlineData("https://example.com/owner/repo")]
    [InlineData("https://github.com/owner/../repo")]
    public void RepoUrl_RejectsUnsafeRemotes(string remote) =>
        Assert.Throws<ArgumentException>(() => GitHostPolicy.ParseGitHubRepository(remote));

    [Fact]
    public void PrDescription_RequiresGreenReport_AndDoesNotCopyRawBuildLogs()
    {
        var row = new PackageReportRow(
            "PKG-1",
            "title",
            "implementer",
            "Accepted",
            "T2",
            "codex",
            "gpt",
            1,
            0,
            1,
            0,
            12,
            "ai/011/pkg",
            "merged",
            null,
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<Hrm.Application.Abstractions.Dispatch.ReviewFinding>()
        );
        var report = new DispatchReport(
            "011",
            "main",
            "https://github.com/owner/repo",
            DateTimeOffset.UtcNow,
            5,
            1,
            1,
            3,
            1,
            new[] { row },
            new IReadOnlyList<string>[] { new[] { "PKG-1" } },
            "integration/011",
            new[] { "PKG-1" },
            Array.Empty<string>(),
            true,
            "secret-from-raw-build-output",
            false
        );

        var body = PrDescriptionBuilder.Build(report);
        Assert.Contains("Build/test: **passed**", body);
        Assert.Contains("PKG-1", body);
        Assert.Contains("Human review", body);
        Assert.DoesNotContain("secret-from-raw-build-output", body);

        Assert.Throws<InvalidOperationException>(() =>
            PrDescriptionBuilder.Build(report with { BuildPassed = false })
        );
    }

    [Fact]
    public async Task GithubApi_PollStateAndComment_UseBearerTokenWithoutLeakingIt()
    {
        var handler = new ApiHandler();
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.github.com/"),
        };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["GIT_HOST_GITHUB_TOKEN"] = "testing-private-token",
                }
            )
            .Build();
        var host = new GitHubHost(client, configuration, Options.Create(new WorkspaceOptions()));

        Assert.Equal(
            "merged",
            await host.GetPullRequestStateAsync("https://github.com/owner/repo", 12, default)
        );
        await host.AddCommentAsync("git@github.com:owner/repo.git", 12, "CI failed", default);

        Assert.Equal(2, handler.Calls);
        Assert.All(handler.AuthSchemes, scheme => Assert.Equal("Bearer", scheme));
        Assert.Contains("repos/owner/repo/pulls/12", handler.Paths[0]);
        Assert.Contains("repos/owner/repo/issues/12/comments", handler.Paths[1]);
    }

    private sealed class ApiHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public List<string?> AuthSchemes { get; } = new();
        public List<string> Paths { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Calls++;
            AuthSchemes.Add(request.Headers.Authorization?.Scheme);
            Paths.Add(request.RequestUri!.AbsolutePath);
            var json =
                request.Method == HttpMethod.Get
                    ? """{"state":"closed","merged_at":"2026-10-13T01:00:00Z"}"""
                    : """{"id":1}""";
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                }
            );
        }
    }
}
