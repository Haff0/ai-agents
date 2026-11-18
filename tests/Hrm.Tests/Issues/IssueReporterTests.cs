using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Hrm.Application.Abstractions.Issues;
using Hrm.Infrastructure.Issues;
using Hrm.Tests.Notifications;

namespace Hrm.Tests.Issues;

public sealed class IssueReporterTests
{
    [Theory]
    [InlineData("github")]
    [InlineData("jira")]
    public async Task Lost_POST_response_is_deduplicated_before_retry_and_only_managed_labels_change(string system)
    {
        var fake = new Tracker(system) { LoseResponse = true };
        var reporter = fake.Reporter;
        var issue = IssueSamples.Incoming(system); var connection = IssueSamples.Policy().Connections.Single(c => c.System == system);
        var report = new IssueReportSnapshot(Guid.NewGuid(), 3, "Completed", "https://github.com/org/repo/pull/23", "open");
        await Assert.ThrowsAsync<HttpRequestException>(() => reporter.ReportAsync(issue, connection, report, "https://hrm.example/work", default));
        await reporter.ReportAsync(issue, connection, report, "https://hrm.example/work", default);
        await reporter.ReportAsync(issue, connection, report, "https://hrm.example/work", default);
        Assert.Equal(1, fake.Posts);
        Assert.Contains("hrm-completed", fake.Labels); Assert.DoesNotContain("hrm-running", fake.Labels);
        Assert.Contains("ai-task", fake.Labels); Assert.Contains("customer-important", fake.Labels);
        Assert.Contains("https://github.com/org/repo/pull/23", fake.CommentText);
        Assert.DoesNotContain("Untrusted acceptance", fake.CommentText);
        Assert.All(fake.Http.Calls, c => Assert.Equal(system == "github" ? "api.github.com" : "example.atlassian.net", c.Url.Host));
    }
    [Fact]
    public async Task GitHub_never_accepts_a_marker_written_by_another_user_and_fails_closed_at_scan_bound()
    {
        var handler = new RecordingHandler(); var report = new IssueReportSnapshot(Guid.NewGuid(), 1, "Running", null, null);
        var forged = "<!-- " + IssueReportContent.Marker(report) + " -->";
        handler.Responder = (req, _) => Task.FromResult(req.RequestUri!.AbsolutePath == "/user"
            ? IssueSamples.Json(new { login = "bot" })
            : IssueSamples.Json(Enumerable.Range(0, 100).Select(_ => new { user = new { login = "attacker" }, body = forged })));
        var reporter = new GitHubIssueReporter(new IssueTrackerClient(new FakeHttpClientFactory(handler)));
        await Assert.ThrowsAsync<IssueTrackerException>(() => reporter.ReportAsync(IssueSamples.Incoming(), IssueSamples.Policy().Connections[0], report, null, default));
        Assert.Equal(11, handler.Calls.Count); Assert.DoesNotContain(handler.Calls, c => c.Method != HttpMethod.Get);
    }
    [Theory]
    [InlineData("https://github.com/org/repo/pull/4?token=secret")]
    [InlineData("https://user:password@github.com/org/repo/pull/4")]
    [InlineData("https://evil.example/pull/4")]
    [InlineData("javascript:alert(1)")]
    public void Reports_do_not_disclose_untrusted_PR_urls(string url)
    {
        var body = IssueReportContent.Body(new(Guid.NewGuid(), 1, "Completed", url, "anything"), null);
        Assert.DoesNotContain(url, body); Assert.DoesNotContain("secret", body);
    }
    [Fact]
    public async Task Http_transport_leaves_retry_to_durable_queue_and_respects_RetryAfter_metadata()
    {
        var handler = new RecordingHandler(); handler.Responder = (_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(3)); return Task.FromResult(response);
        };
        var client = new IssueTrackerClient(new FakeHttpClientFactory(handler));
        var ex = await Assert.ThrowsAsync<IssueTrackerException>(() => client.SendAsync(IssueSamples.Policy().Connections[0], HttpMethod.Post, "repos/org/repo/issues/17/comments", new { body = "safe" }, default));
        Assert.True(ex.Retryable); Assert.Equal(TimeSpan.FromMinutes(3), ex.RetryAfter); Assert.Single(handler.Calls);
        Assert.Equal("Bearer fake-pat", handler.Calls[0].Header("Authorization"));
        Assert.Equal("2022-11-28", handler.Calls[0].Header("X-GitHub-Api-Version"));
    }
    [Theory]
    [InlineData("https://evil.example/path")]
    [InlineData("/rest/api/3/myself")]
    [InlineData("../private")]
    public async Task Transport_rejects_external_or_parent_paths(string path)
    {
        var handler = new RecordingHandler(); var client = new IssueTrackerClient(new FakeHttpClientFactory(handler));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync(IssueSamples.Policy().Connections[0], path, default));
        Assert.Empty(handler.Calls);
    }
    private sealed class Tracker
    {
        public RecordingHandler Http { get; } = new();
        public HashSet<string> Labels { get; } = ["hrm-running", "ai-task", "customer-important"];
        public bool LoseResponse { get; set; }
        public int Posts { get; private set; }
        public string CommentText { get; private set; } = "";
        private JsonElement _comment;
        public IIssueReporter Reporter { get; }
        public Tracker(string system)
        {
            var client = new IssueTrackerClient(new FakeHttpClientFactory(Http));
            Reporter = system == "github" ? new GitHubIssueReporter(client) : new JiraIssueReporter(client);
            Http.Responder = async (req, ct) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path == "/user") return IssueSamples.Json(new { login = "bot" });
                if (path.EndsWith("/myself", StringComparison.Ordinal)) return IssueSamples.Json(new { accountId = "bot" });
                if (path.EndsWith("/comments", StringComparison.Ordinal) || path.EndsWith("/comment", StringComparison.Ordinal))
                {
                    if (req.Method == HttpMethod.Get)
                    {
                        object[] rows = Posts == 0 ? [] : system == "github" ? [new { user = new { login = "bot" }, body = CommentText }]
                            : [new { author = new { accountId = "bot" }, body = _comment }];
                        return system == "github" ? IssueSamples.Json(rows) : IssueSamples.Json(new { comments = rows, startAt = 0, total = rows.Length });
                    }
                    using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                    _comment = body.RootElement.GetProperty("body").Clone();
                    CommentText = system == "github" ? _comment.GetString()! : JiraIssueSource.PlainText(_comment);
                    Posts++;
                    if (LoseResponse) { LoseResponse = false; throw new HttpRequestException("response lost after commit"); }
                    return IssueSamples.Json(new { id = 1 });
                }
                if (req.Method == HttpMethod.Delete) { Labels.Remove(Uri.UnescapeDataString(path.Split('/')[^1])); return new(HttpStatusCode.NoContent); }
                if (req.Method == HttpMethod.Put)
                {
                    using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                    foreach (var op in body.RootElement.GetProperty("update").GetProperty("labels").EnumerateArray())
                    { if (op.TryGetProperty("add", out var add)) Labels.Add(add.GetString()!); else Labels.Remove(op.GetProperty("remove").GetString()!); }
                    return new(HttpStatusCode.NoContent);
                }
                if (req.Method == HttpMethod.Post && path.EndsWith("/labels", StringComparison.Ordinal))
                {
                    using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                    foreach (var label in body.RootElement.GetProperty("labels").EnumerateArray()) Labels.Add(label.GetString()!);
                    return IssueSamples.Json(new { });
                }
                return system == "github" ? IssueSamples.Json(new { labels = Labels.Select(l => new { name = l }) })
                    : IssueSamples.Json(new { fields = new { labels = Labels.ToArray() } });
            };
        }
    }
}
