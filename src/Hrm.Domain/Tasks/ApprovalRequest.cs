using System.Security.Cryptography;
using System.Text;
using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Tasks;

public enum ApprovalStage
{
    Plan,
    Diff,
}

public enum ApprovalDecision
{
    Pending,
    Approved,
    Rejected,
    Expired,
}

/// <summary>Durable, tenant-scoped review of a specific immutable plan/diff snapshot.</summary>
public sealed class ApprovalRequest : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid WorkRequestId { get; private set; }
    public ApprovalStage Stage { get; private set; }
    public ApprovalDecision Decision { get; private set; }
    public string Snapshot { get; private set; } = string.Empty;
    public string SnapshotHash { get; private set; } = string.Empty;
    public string Reasons { get; private set; } = string.Empty;
    public DateTime CreatedUtc { get; private set; }
    public DateTime ExpiresUtc { get; private set; }
    public DateTime? DecidedUtc { get; private set; }
    public string? DecidedBy { get; private set; }
    public string? DecisionReason { get; private set; }
    public Guid Version { get; private set; } = Guid.NewGuid();

    private ApprovalRequest() { }

    public static ApprovalRequest Create(
        WorkRequest request,
        ApprovalStage stage,
        string snapshot,
        IEnumerable<string> reasons,
        DateTime nowUtc,
        TimeSpan ttl
    )
    {
        if (request.Status != WorkRequestStatus.Running)
            throw new InvalidOperationException("Approval can only be requested while running.");
        if (ttl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ttl));
        if (string.IsNullOrWhiteSpace(snapshot) || snapshot.Length > 20000)
            throw new ArgumentException(
                "Approval snapshot must have 1..20000 characters.",
                nameof(snapshot)
            );

        return new ApprovalRequest
        {
            Id = Guid.NewGuid(),
            TenantId = request.TenantId,
            ProjectId = request.ProjectId,
            WorkRequestId = request.Id,
            Stage = stage,
            Decision = ApprovalDecision.Pending,
            Snapshot = snapshot,
            SnapshotHash = HashOf(snapshot),
            Reasons = string.Join(",", reasons.Take(20).Select(r => r.Length > 100 ? r[..100] : r)),
            CreatedUtc = nowUtc,
            ExpiresUtc = nowUtc.Add(ttl),
        };
    }

    public static string HashOf(string snapshot) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot))).ToLowerInvariant();

    /// <returns>False when the exact same decision was already committed (idempotent).</returns>
    public bool Decide(
        string expectedHash,
        string actor,
        bool approve,
        string? reason,
        DateTime nowUtc
    )
    {
        if (!string.Equals(expectedHash, SnapshotHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Approval snapshot hash mismatch.");
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > 200)
            throw new ArgumentException("Approver identity is required (max 200).", nameof(actor));
        if (reason?.Length > 1000)
            throw new ArgumentException("Reason too long.", nameof(reason));
        var desired = approve ? ApprovalDecision.Approved : ApprovalDecision.Rejected;
        if (Decision == desired)
        {
            if (DecidedBy == actor)
                return false;
            throw new InvalidOperationException(
                "Decision has already been recorded by another approver."
            );
        }
        if (Decision != ApprovalDecision.Pending)
            throw new InvalidOperationException("Approval already decided.");
        if (nowUtc >= ExpiresUtc)
            throw new InvalidOperationException("Approval has expired.");

        Decision = desired;
        DecidedBy = actor;
        DecidedUtc = nowUtc;
        DecisionReason = reason;
        Version = Guid.NewGuid();
        return true;
    }

    public bool Expire(DateTime nowUtc)
    {
        if (Decision != ApprovalDecision.Pending || nowUtc < ExpiresUtc)
            return false;
        Decision = ApprovalDecision.Expired;
        DecidedUtc = nowUtc;
        DecisionReason = "Approval deadline exceeded";
        Version = Guid.NewGuid();
        return true;
    }
}
