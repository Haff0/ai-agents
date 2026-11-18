namespace Hrm.Application.Abstractions.Issues;

public sealed class IntakePolicy
{
    public const string SectionName = "IssueIntake";
    public bool Enabled { get; set; }
    public bool DispatcherEnabled { get; set; } = true;
    public int MaxPayloadBytes { get; set; } = 1024 * 1024;
    public int MaxAttempts { get; set; } = 8;
    public int RetentionDays { get; set; } = 14;
    public string PublicBaseUrl { get; set; } = "";
    public List<IssueConnection> Connections { get; set; } = [];
}
public sealed class IssueConnection
{
    public string System { get; set; } = "github";
    public string Id { get; set; } = "default";
    public string WebhookSecret { get; set; } = "";
    public string ApiToken { get; set; } = "";
    public string SiteUrl { get; set; } = "";
    public string Email { get; set; } = "";
    public string TriggerLabel { get; set; } = "ai-task";
    public List<IssueBinding> Bindings { get; set; } = [];
}
public sealed class IssueBinding
{
    /// <summary>GitHub owner/repo or Jira project key; never supplied as an execution repo/branch.</summary>
    public string Resource { get; set; } = "";
    public Guid TenantId { get; set; }
    public Guid ProjectId { get; set; }
    public List<string> AllowedActors { get; set; } = [];
}
public sealed record IncomingIssue(string System, string Connection, string Resource, string Key, string Url,
    string Actor, string Title, string Body, Guid TenantId, Guid ProjectId);
public interface IIssueSource
{
    string System { get; }
    bool VerifySignature(ReadOnlySpan<byte> payload, string signature, IssueConnection connection);
    IncomingIssue? Parse(ReadOnlyMemory<byte> payload, string eventName, IssueConnection connection);
    Task<bool> AuthorizeAsync(IncomingIssue issue, IssueConnection connection, CancellationToken ct);
}
public interface IIssueInbox
{
    Task AcceptAsync(IncomingIssue issue, string deliveryId, CancellationToken ct);
}
public sealed record IssueReportSnapshot(Guid WorkRequestId, long Sequence, string Status, string? PullRequestUrl, string? PullRequestState);
public interface IIssueReporter
{
    string System { get; }
    Task ReportAsync(IncomingIssue issue, IssueConnection connection, IssueReportSnapshot report, string? workRequestUrl, CancellationToken ct);
}
public sealed class IssueTrackerException(bool retryable, int? status = null, TimeSpan? retryAfter = null)
    : Exception("Issue tracker request failed; provider response omitted.")
{
    public bool Retryable { get; } = retryable;
    public int? Status { get; } = status;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public sealed record ExternalReceiptInfo(Guid? WorkRequestId);
public interface IExternalIssueReceipts
{
    Task<ExternalReceiptInfo?> FindAsync(string system, string key, CancellationToken ct);
    void Stage(Hrm.Domain.Tasks.WorkRequest request);
}
public interface IIssueReportOutbox
{
    void Stage(Hrm.Domain.Tasks.WorkRequest request);
}
