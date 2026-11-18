using Hrm.Application.Abstractions.Issues;

namespace Hrm.Infrastructure.Issues;

public sealed class GitHubIssueReporter(IssueTrackerClient client) : IIssueReporter
{
    public string System => "github";

    public async Task ReportAsync(
        IncomingIssue issue,
        IssueConnection connection,
        IssueReportSnapshot report,
        string? workRequestUrl,
        CancellationToken ct
    )
    {
        var path = $"repos/{issue.Resource}/issues/{issue.Key[(issue.Key.LastIndexOf('#') + 1)..]}";
        var marker = "<!-- " + IssueReportContent.Marker(report) + " -->";
        if (!await HasMarkerAsync(connection, path, marker, ct))
        {
            using var posted = await client.SendAsync(
                connection,
                HttpMethod.Post,
                path + "/comments",
                new { body = IssueReportContent.Body(report, workRequestUrl) + "\n\n" + marker },
                ct
            );
        }
        var desired = IssueReportContent.Label(report);
        using var current = await client.GetAsync(connection, path, ct);
        var labels = current!
            .RootElement.GetProperty("labels")
            .EnumerateArray()
            .Select(l => IssuePayload.Text(l, "name"))
            .ToArray();
        if (!labels.Contains(desired, StringComparer.Ordinal))
        {
            await EnsureLabelExistsAsync(connection, issue.Resource, desired, ct);
            using var added = await client.SendAsync(
                connection,
                HttpMethod.Post,
                path + "/labels",
                new { labels = new[] { desired } },
                ct
            );
        }
        foreach (
            var old in labels.Where(l =>
                l != desired && IssueReportContent.ManagedLabels.Contains(l, StringComparer.Ordinal)
            )
        )
        {
            using var removed = await client.SendAsync(
                connection,
                HttpMethod.Delete,
                path + "/labels/" + Uri.EscapeDataString(old),
                null,
                ct,
                missingIsNull: true
            );
        }
    }

    /// <summary>Đã có comment báo cáo của chính bot (kết thúc bằng marker) trong 10 trang đầu chưa; không chứng minh được thì thất bại đóng.</summary>
    private async Task<bool> HasMarkerAsync(
        IssueConnection connection,
        string path,
        string marker,
        CancellationToken ct
    )
    {
        using var identity = await client.GetAsync(connection, "user", ct);
        var login = IssuePayload.Text(identity!.RootElement, "login");
        if (login.Length == 0)
            throw new IssueTrackerException(false);
        for (var page = 1; page <= 10; page++)
        {
            using var comments = await client.GetAsync(
                connection,
                path + $"/comments?per_page=100&page={page}",
                ct
            );
            var rows = comments!.RootElement.EnumerateArray().ToArray();
            var found = rows.Any(c =>
                string.Equals(
                    IssuePayload.Text(c.GetProperty("user"), "login"),
                    login,
                    StringComparison.OrdinalIgnoreCase
                ) && IssuePayload.Text(c, "body").EndsWith(marker, StringComparison.Ordinal)
            );
            if (found)
                return true;
            if (rows.Length < 100)
                return false;
            if (page == 10)
                throw new IssueTrackerException(false); // fail closed: cannot prove this marker is absent
        }
        return false;
    }

    /// <summary>Tạo label nếu chưa có; nếu bị tạo song song (422) thì chỉ cần đọc lại được là đủ.</summary>
    private async Task EnsureLabelExistsAsync(
        IssueConnection connection,
        string resource,
        string desired,
        CancellationToken ct
    )
    {
        using var existing = await client.GetAsync(
            connection,
            $"repos/{resource}/labels/{desired}",
            ct,
            missingIsNull: true
        );
        if (existing is not null)
            return;
        try
        {
            using var created = await client.SendAsync(
                connection,
                HttpMethod.Post,
                $"repos/{resource}/labels",
                new { name = desired, color = "6f42c1" },
                ct
            );
        }
        catch (IssueTrackerException ex) when (ex.Status == 422)
        {
            using var raced = await client.GetAsync(
                connection,
                $"repos/{resource}/labels/{desired}",
                ct
            );
            if (raced is null)
                throw;
        }
    }
}
