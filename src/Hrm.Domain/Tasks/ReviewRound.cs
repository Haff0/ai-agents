using System.Security.Cryptography;
using System.Text;
using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Tasks;

public enum ReviewRoundState
{
    Pending,
    Running,
    AwaitingApproval,
    Ready,
    Publishing,
    Reporting,
    Completed,
}

public sealed class ReviewRound : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid WorkRequestId { get; private set; }
    public int Index { get; private set; }
    public string TriggerKind { get; private set; } = "ReviewFix";
    public string HeadBranch { get; private set; } = "";
    public string HeadSha { get; private set; } = "";
    public string BaseBranch { get; private set; } = "";
    public string FeedbackJson { get; private set; } = "[]";
    public string? ClassificationJson { get; private set; }
    public string? Snapshot { get; private set; }
    public string? SnapshotHash { get; private set; }
    public ReviewRoundState State { get; private set; }
    public string Outcome { get; private set; } = "Pending";
    public string? CommitSha { get; private set; }
    public bool Published { get; private set; }
    public int PublishAttempts { get; private set; }

    public void BeginPublishAttempt(DateTime now)
    {
        if (State != ReviewRoundState.Publishing || PublishAttempts >= 3)
            throw new InvalidOperationException("Review publication retry limit reached.");
        PublishAttempts++;
        Touch(now);
    }

    public bool ReviewRequested { get; private set; }
    public bool CancelRequested { get; private set; }
    public decimal BudgetUsd { get; private set; }
    public decimal? CostUsd { get; private set; }
    public string? ApprovedBy { get; private set; }
    public DateTime? ApprovalExpiresUtc { get; private set; }
    public string? LeaseOwner { get; private set; }
    public DateTime? LeaseExpiresUtc { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public Guid Version { get; private set; }

    private ReviewRound() { }

    public static ReviewRound Create(
        Guid tenant,
        Guid work,
        int index,
        string kind,
        string branch,
        string head,
        string baseBranch,
        string feedback,
        decimal budget,
        DateTime now
    )
    {
        if (
            tenant == Guid.Empty
            || work == Guid.Empty
            || index is < 1 or > 3
            || budget <= 0
            || feedback.Length > 3_200_000
            || kind is not ("ReviewFix" or "CiFailure")
            || string.IsNullOrWhiteSpace(branch)
            || branch.Length > 255
            || head.Length is not (40 or 64)
            || head.Any(c => !char.IsAsciiHexDigit(c))
            || string.IsNullOrWhiteSpace(baseBranch)
            || baseBranch.Length > 255
        )
            throw new ArgumentException("Invalid review round identity/snapshot/limits.");
        return new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenant,
            WorkRequestId = work,
            Index = index,
            TriggerKind = kind,
            HeadBranch = branch,
            HeadSha = head,
            BaseBranch = baseBranch,
            FeedbackJson = feedback,
            BudgetUsd = budget,
            CreatedUtc = now,
            UpdatedUtc = now,
            Version = Guid.NewGuid(),
        };
    }

    public bool Claim(string owner, DateTime now, TimeSpan lease)
    {
        if (
            string.IsNullOrWhiteSpace(owner)
            || owner.Length > 128
            || lease <= TimeSpan.Zero
            || lease > TimeSpan.FromMinutes(10)
        )
            throw new ArgumentException("Invalid review lease.");
        if (
            State is ReviewRoundState.Completed or ReviewRoundState.AwaitingApproval
            || LeaseExpiresUtc > now
        )
            return false;
        if (State == ReviewRoundState.Running)
        {
            // Never replay an uncertain paid invocation after a crash. A new human event may use the next round.
            State = ReviewRoundState.Reporting;
            Outcome = "Interrupted; needs human review";
        }
        else if (State == ReviewRoundState.Pending)
        {
            State = ReviewRoundState.Running;
            Outcome = "Running";
        }
        else if (State == ReviewRoundState.Ready)
            State = ReviewRoundState.Publishing;
        LeaseOwner = owner;
        LeaseExpiresUtc = now + lease;
        Touch(now);
        return true;
    }

    public void Release(DateTime now)
    {
        LeaseOwner = null;
        LeaseExpiresUtc = now;
        Touch(now);
    }

    public void Renew(string owner, DateTime now, TimeSpan lease)
    {
        if (LeaseOwner != owner || LeaseExpiresUtc <= now)
            throw new InvalidOperationException("Review lease lost.");
        LeaseExpiresUtc = now + lease;
    }

    public void Classify(string json, DateTime now)
    {
        if (State != ReviewRoundState.Running || json.Length > 3_500_000)
            throw new InvalidOperationException("Invalid review classification transition.");
        ClassificationJson = json;
        Touch(now);
    }

    public void Prepare(string snapshot, bool approval, DateTime now, int expiryHours)
    {
        if (
            State != ReviewRoundState.Running
            || Snapshot is not null
            || snapshot.Length is < 1 or > 2_000_000
            || expiryHours is < 1 or > 720
        )
            throw new InvalidOperationException("Review diff must be prepared exactly once.");
        Snapshot = snapshot;
        SnapshotHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)));
        State = approval ? ReviewRoundState.AwaitingApproval : ReviewRoundState.Ready;
        Outcome = approval ? "AwaitingApproval" : "Ready";
        ApprovalExpiresUtc = approval ? now.AddHours(expiryHours) : null;
        LeaseOwner = null;
        LeaseExpiresUtc = null;
        Touch(now);
    }

    public bool Decide(string hash, string actor, bool approve, DateTime now)
    {
        if (SnapshotHash != hash || string.IsNullOrWhiteSpace(actor) || actor.Length > 200)
            return false;
        if (
            ApprovedBy == actor
            && approve
            && State is ReviewRoundState.Ready or ReviewRoundState.Publishing
        )
            return true;
        if (State != ReviewRoundState.AwaitingApproval || ApprovalExpiresUtc <= now)
            return false;
        ApprovedBy = actor;
        State = approve ? ReviewRoundState.Ready : ReviewRoundState.Reporting;
        Outcome = approve ? "Approved" : "Rejected by maintainer";
        Touch(now);
        return true;
    }

    public void RecordCommit(string sha, DateTime now)
    {
        if (
            State != ReviewRoundState.Publishing
            || sha.Length is not (40 or 64)
            || sha.Any(c => !char.IsAsciiHexDigit(c))
            || CommitSha is not null && CommitSha != sha
        )
            throw new InvalidOperationException(
                "Review publication must preserve the exact prepared commit."
            );
        CommitSha = sha;
        Touch(now);
    }

    public void MarkPublished(DateTime now)
    {
        if (State != ReviewRoundState.Publishing || CommitSha is null)
            throw new InvalidOperationException("Missing published review commit.");
        Published = true;
        State = ReviewRoundState.Reporting;
        Outcome = "Published";
        Touch(now);
    }

    public void Report(string outcome, DateTime now)
    {
        if (
            State == ReviewRoundState.Completed
            || string.IsNullOrWhiteSpace(outcome)
            || outcome.Length > 500
        )
            throw new ArgumentException("Unbounded review outcome.");
        State = ReviewRoundState.Reporting;
        Outcome = outcome;
        Touch(now);
    }

    public void Cancel(DateTime now)
    {
        if (State == ReviewRoundState.Completed)
            return;
        CancelRequested = true;
        if (
            State
            is ReviewRoundState.Pending
                or ReviewRoundState.Ready
                or ReviewRoundState.AwaitingApproval
        )
            Report("Cancelled", now);
        Touch(now);
    }

    public void ExpireApproval(DateTime now)
    {
        if (State == ReviewRoundState.AwaitingApproval && ApprovalExpiresUtc <= now)
            Report("Approval expired", now);
    }

    public void Finish(decimal? cost, bool reviewRequested, DateTime now)
    {
        if (State != ReviewRoundState.Reporting || cost is < 0)
            throw new InvalidOperationException("Review round cannot complete yet.");
        CostUsd = cost;
        ReviewRequested = reviewRequested;
        State = ReviewRoundState.Completed;
        LeaseOwner = null;
        LeaseExpiresUtc = null;
        Touch(now);
    }

    public void PurgeContent()
    {
        if (State != ReviewRoundState.Completed)
            throw new InvalidOperationException("Active review content cannot be purged.");
        FeedbackJson = "[]";
        ClassificationJson = null;
        Snapshot = null;
    }

    private void Touch(DateTime now)
    {
        UpdatedUtc = now;
        Version = Guid.NewGuid();
    }
}
