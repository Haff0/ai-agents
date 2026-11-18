using System.Text.Json;
using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Repositories;

public sealed class WorkRequestRepo : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid WorkRequestId { get; private set; }
    public string Alias { get; private set; } = "";
    public string RepoUrl { get; private set; } = "";
    public string BaseBranch { get; private set; } = "";
    public string Role { get; private set; } = "";
    public string DependsOnJson { get; private set; } = "[]";
    public string State { get; private set; } = "Pending";
    public string? ValidationCommandsJson { get; private set; }

    public void Pin(string sha, string validationCommands)
    {
        if (
            State != "Pending"
            || BaseCommit is not null
            || sha.Length is not (40 or 64)
            || sha.Any(c => !char.IsAsciiHexDigit(c))
            || validationCommands.Length > 12000
        )
            throw new InvalidOperationException(
                "Repository base/validation snapshot is immutable."
            );
        BaseCommit = sha;
        ValidationCommandsJson = validationCommands;
        Touch();
    }

    public string? BaseCommit { get; private set; }
    public string? Snapshot { get; private set; }
    public string? Context { get; private set; }
    public string? Outcome { get; private set; }
    public string? CommitSha { get; private set; }
    public string? PullRequestUrl { get; private set; }
    public int? PullRequestNumber { get; private set; }
    public string? PullRequestState { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public Guid Version { get; private set; } = Guid.NewGuid();

    private WorkRequestRepo() { }

    public static WorkRequestRepo Create(Guid tenant, Guid work, RepoTarget target) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenant,
            WorkRequestId = work,
            Alias = target.Alias,
            RepoUrl = target.RepoUrl,
            BaseBranch = target.BaseBranch,
            Role = target.Role,
            DependsOnJson = JsonSerializer.Serialize(target.DependsOn ?? []),
            UpdatedUtc = DateTime.UtcNow,
        };

    public void Begin()
    {
        if (State != "Pending")
            throw new InvalidOperationException("Repository execution is not pending.");
        State = "Running";
        Touch();
    }

    public void Accept(string head, string? snapshot, string context, bool readOnly)
    {
        if (
            State != "Running"
            || Role == "readonly" && !readOnly
            || BaseCommit is not null && BaseCommit != head
            || head.Length is not (40 or 64)
            || head.Any(c => !char.IsAsciiHexDigit(c))
            || snapshot?.Length > 2_000_000
            || context.Length > 12000
            || !readOnly && string.IsNullOrWhiteSpace(snapshot)
        )
            throw new InvalidOperationException("Repository artifact is invalid.");
        BaseCommit = head;
        Snapshot = snapshot;
        Context = context;
        State = readOnly ? "ReadOnly" : "Accepted";
        Outcome = "Verified";
        Touch();
    }

    public void Block(string reason)
    {
        if (reason.Length > 500)
            throw new ArgumentException("Unbounded repository outcome.");
        State = "Blocked";
        Outcome = reason;
        Touch();
    }

    public void ResetBlocked()
    {
        if (State != "Blocked")
            return;
        State = "Pending";
        Outcome = null;
        Snapshot = null;
        Context = null;
        BaseCommit = null;
        ValidationCommandsJson = null;
        Touch();
    }

    public void RecordCommit(string sha)
    {
        if (
            State is not ("Accepted" or "Published")
            || sha.Length is not (40 or 64)
            || sha.Any(c => !char.IsAsciiHexDigit(c))
            || CommitSha is not null && CommitSha != sha
        )
            throw new InvalidOperationException("Repository publication identity changed.");
        CommitSha = sha;
        Touch();
    }

    public void Link(string url, int number, string state)
    {
        if (Role == "readonly" || CommitSha is null || number < 1 || url.Length > 2000)
            throw new InvalidOperationException("Invalid writable repository PR.");
        PullRequestUrl = url;
        PullRequestNumber = number;
        PullRequestState = state;
        State = "Published";
        Touch();
    }

    public void UpdatePullRequest(string state)
    {
        PullRequestState = state;
        Touch();
    }

    public void PurgeContent()
    {
        if (State is "Running" or "Pending")
            throw new InvalidOperationException("Active repository content cannot be purged.");
        Snapshot = null;
        Context = null;
        Outcome = null;
        ValidationCommandsJson = null;
        Touch();
    }

    private void Touch()
    {
        UpdatedUtc = DateTime.UtcNow;
        Version = Guid.NewGuid();
    }
}
