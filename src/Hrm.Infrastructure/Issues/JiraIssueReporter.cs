using Hrm.Application.Abstractions.Issues;

namespace Hrm.Infrastructure.Issues;

public sealed class JiraIssueReporter(IssueTrackerClient client) : IIssueReporter
{
    public string System => "jira";
    public async Task ReportAsync(IncomingIssue issue, IssueConnection connection, IssueReportSnapshot report, string? workRequestUrl, CancellationToken ct)
    {
        var path = "rest/api/3/issue/" + issue.Key[(issue.Key.LastIndexOf(':') + 1)..];
        var marker = "[" + IssueReportContent.Marker(report) + "]";
        using var identity = await client.GetAsync(connection, "rest/api/3/myself", ct);
        var account = IssuePayload.Text(identity!.RootElement, "accountId");
        if (account.Length == 0) throw new IssueTrackerException(false);
        var found = false;
        for (var page = 0; page < 10; page++)
        {
            using var comments = await client.GetAsync(connection, path + $"/comment?maxResults=100&startAt={page * 100}&orderBy=created", ct);
            var root = comments!.RootElement;
            var rows = root.GetProperty("comments").EnumerateArray().ToArray();
            found = rows.Any(c => IssuePayload.Text(c.GetProperty("author"), "accountId") == account
                && JiraIssueSource.PlainText(c.GetProperty("body")).TrimEnd().EndsWith(marker, StringComparison.Ordinal));
            var consumed = root.GetProperty("startAt").GetInt32() + rows.Length;
            if (found || consumed >= root.GetProperty("total").GetInt32()) break;
            // Jira may cap the requested page size. Never skip a page or assert absence on a truncated listing.
            if (rows.Length != 100 || page == 9) throw new IssueTrackerException(false);
        }
        if (!found)
        {
            var text = IssueReportContent.Body(report, workRequestUrl) + "\n\n" + marker;
            using var posted = await client.SendAsync(connection, HttpMethod.Post, path + "/comment", new
            {
                body = new { type = "doc", version = 1, content = new[] { new { type = "paragraph", content = new[] { new { type = "text", text } } } } }
            }, ct);
        }
        using var current = await client.GetAsync(connection, path + "?fields=labels", ct);
        var labels = current!.RootElement.GetProperty("fields").GetProperty("labels").EnumerateArray().Select(l => l.GetString()!).ToArray();
        var desired = IssueReportContent.Label(report);
        var operations = new List<Dictionary<string, string>>();
        if (!labels.Contains(desired, StringComparer.Ordinal)) operations.Add(new() { ["add"] = desired });
        operations.AddRange(labels.Where(l => l != desired && IssueReportContent.ManagedLabels.Contains(l, StringComparer.Ordinal))
            .Select(l => new Dictionary<string, string> { ["remove"] = l }));
        if (operations.Count > 0)
        {
            using var updated = await client.SendAsync(connection, HttpMethod.Put, path, new { update = new { labels = operations } }, ct);
        }
    }
}
