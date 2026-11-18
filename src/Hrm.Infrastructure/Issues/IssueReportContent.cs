using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Issues;

namespace Hrm.Infrastructure.Issues;

public static class IssueReportContent
{
    public static readonly string[] ManagedLabels = ["hrm-queued", "hrm-running", "hrm-completed", "hrm-failed", "hrm-cancelling", "hrm-cancelled", "hrm-awaitingapproval"];
    public static string Label(IssueReportSnapshot report)
    {
        var label = "hrm-" + report.Status.ToLowerInvariant();
        return ManagedLabels.Contains(label, StringComparer.Ordinal) ? label : throw new InvalidOperationException("Unknown report status.");
    }
    public static string Marker(IssueReportSnapshot report) => $"hrm-report:{report.WorkRequestId:N}:{report.Sequence}";
    public static string Body(IssueReportSnapshot report, string? workUrl)
    {
        _ = Label(report);
        var text = $"HRM work request {report.WorkRequestId}: {report.Status}.";
        if (workUrl is not null) text += "\nWork request: " + workUrl;
        // Only the canonical PR URL is disclosed. AI output, issue text and logs never become a comment.
        if (report.PullRequestUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == "https" && uri.Host == "github.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.Query.Length == 0 && uri.Fragment.Length == 0
            && Regex.IsMatch(uri.AbsolutePath, "^/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/pull/[1-9][0-9]*$", RegexOptions.NonBacktracking))
            text += "\nPull request: " + uri.AbsoluteUri;
        return text;
    }
}
