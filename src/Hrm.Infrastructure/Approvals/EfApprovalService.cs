using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Security;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Contracts.Events;
using Hrm.Domain.Audit;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Approvals;

/// <summary>Coordinates tenant-scoped approval changes and queues resumptions atomically with an outbox event.</summary>
public sealed class EfApprovalService : IApprovalService
{
    private readonly AppDbContext _db;
    private readonly IEventOutbox _outbox;
    private readonly ApprovalOptions _options;
    private readonly IOutputRedactor _redactor;
    private readonly INotificationOutbox? _notifications;

    public EfApprovalService(
        AppDbContext db,
        IEventOutbox outbox,
        IOptions<ApprovalOptions> options,
        IOutputRedactor? redactor = null,
        INotificationOutbox? notifications = null
    )
    {
        _db = db;
        _outbox = outbox;
        _options = options.Value;
        _redactor = redactor ?? new DefaultOutputRedactor();
        _notifications = notifications;
        _options.Validate();
    }

    public async Task<ApprovalInfo?> GetLatestAsync(Guid workRequestId, CancellationToken ct)
    {
        var approval = await _db
            .ApprovalRequests.AsNoTracking()
            .Where(x => x.WorkRequestId == workRequestId)
            .OrderByDescending(x => x.CreatedUtc)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct);
        return approval is null ? null : ToInfo(approval);
    }

    public async Task<string?> GetApprovedPlanAsync(Guid workRequestId, CancellationToken ct)
    {
        var a = await _db
            .ApprovalRequests.AsNoTracking()
            .Where(x => x.WorkRequestId == workRequestId && x.Stage == ApprovalStage.Plan)
            .OrderByDescending(x => x.CreatedUtc)
            .FirstOrDefaultAsync(ct);
        return a?.Decision == ApprovalDecision.Approved ? a.Snapshot : null;
    }

    public async Task<string?> GetApprovedDiffSummaryAsync(
        Guid workRequestId,
        CancellationToken ct
    ) => (await GetApprovedDiffAsync(workRequestId, ct))?.Summary;

    public async Task<DiffApprovalPayload?> GetApprovedDiffAsync(
        Guid workRequestId,
        CancellationToken ct
    )
    {
        var a = await _db
            .ApprovalRequests.AsNoTracking()
            .Where(x => x.WorkRequestId == workRequestId && x.Stage == ApprovalStage.Diff)
            .OrderByDescending(x => x.CreatedUtc)
            .FirstOrDefaultAsync(ct);
        if (a?.Decision != ApprovalDecision.Approved)
            return null;
        if (
            !string.Equals(
                ApprovalRequest.HashOf(a.Snapshot),
                a.SnapshotHash,
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new InvalidOperationException("Approved diff snapshot hash is invalid.");
        return System.Text.Json.JsonSerializer.Deserialize<DiffApprovalPayload>(a.Snapshot);
    }

    public async Task RequestDiffAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        IReadOnlyList<string> reasons,
        CancellationToken ct
    )
    {
        if (request.Status != WorkRequestStatus.Running)
            throw new InvalidOperationException("Cannot request diff approval unless Running.");
        if (string.IsNullOrWhiteSpace(diff.BaseCommit) || string.IsNullOrWhiteSpace(diff.Patch))
            throw new InvalidOperationException(
                "Diff approval requires a nonempty patch and base commit."
            );

        var serialized = System.Text.Json.JsonSerializer.Serialize(diff);
        var snapshot = _redactor.Redact(serialized);
        // A diff is executable evidence. Redaction must not silently change what was reviewed.
        if (!string.Equals(snapshot, serialized, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Diff contains sensitive data; remove it before requesting approval."
            );
        // Never store a truncated patch: a partial review could hide a dangerous change.
        if (snapshot.Length > 20000)
            throw new InvalidOperationException(
                "Diff too large for approval snapshot; split the request."
            );

        var approval = ApprovalRequest.Create(
            request,
            ApprovalStage.Diff,
            snapshot,
            reasons,
            DateTime.UtcNow,
            TimeSpan.FromHours(_options.ExpiryHours)
        );
        _db.ApprovalRequests.Add(approval);
        request.AwaitApproval();
        if (_notifications is not null)
            await _notifications.EnqueueAsync(
                NotificationEventType.ApprovalRequired,
                request,
                request.Id.ToString("N"),
                ct
            );
        _db.AuditEntries.Add(
            AuditEntry.Create(
                request.TenantId,
                DateTime.UtcNow,
                AuditActorTypes.Worker,
                "approval-gate",
                "approval.requested",
                AuditTargetTypes.WorkRequest,
                request.Id.ToString("D"),
                AuditOutcome.Success,
                metadataJson: System.Text.Json.JsonSerializer.Serialize(
                    new
                    {
                        approvalId = approval.Id,
                        stage = "Diff",
                        hash = approval.SnapshotHash,
                    }
                )
            )
        );
        await _db.SaveChangesAsync(ct);
    }

    public async Task RequestPlanAsync(WorkRequest request, string plan, CancellationToken ct)
    {
        if (request.Status != WorkRequestStatus.Running)
            throw new InvalidOperationException("Cannot pause request that is not Running.");
        var snapshot = _redactor.Redact(plan);
        if (snapshot.Length > 20000)
            throw new InvalidOperationException(
                "Plan too large for approval snapshot; split the request."
            );
        var approval = ApprovalRequest.Create(
            request,
            ApprovalStage.Plan,
            snapshot,
            new[] { "human_review_before_execution" },
            DateTime.UtcNow,
            TimeSpan.FromHours(_options.ExpiryHours)
        );
        _db.ApprovalRequests.Add(approval);
        request.AwaitApproval();
        _db.AuditEntries.Add(
            AuditEntry.Create(
                request.TenantId,
                DateTime.UtcNow,
                AuditActorTypes.Worker,
                "approval-gate",
                "approval.requested",
                AuditTargetTypes.WorkRequest,
                request.Id.ToString("D"),
                AuditOutcome.Success,
                metadataJson: System.Text.Json.JsonSerializer.Serialize(
                    new
                    {
                        approvalId = approval.Id,
                        stage = "Plan",
                        hash = approval.SnapshotHash,
                    }
                )
            )
        );
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Phần người quyết định của một lần duyệt: hash mong đợi, kết quả, người duyệt, lý do và correlation id.</summary>
    private sealed record Verdict(
        string ExpectedHash,
        bool Approve,
        string Actor,
        string? Reason,
        string CorrelationId
    );

    public async Task<ApprovalOperationResult> DecideAsync(
        Guid workRequestId,
        string expectedHash,
        bool approve,
        string actor,
        string? reason,
        string correlationId,
        CancellationToken ct
    )
    {
        var verdict = new Verdict(expectedHash, approve, actor, reason, correlationId);
        var work = await _db.WorkRequests.FirstOrDefaultAsync(x => x.Id == workRequestId, ct);
        if (work is null)
            return new(ApprovalOperationOutcome.NotFound);
        var approval = await _db
            .ApprovalRequests.Where(x => x.WorkRequestId == workRequestId)
            .OrderByDescending(x => x.CreatedUtc)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (approval is null)
            return new(ApprovalOperationOutcome.NotFound);
        if (
            string.IsNullOrWhiteSpace(expectedHash)
            || !string.Equals(
                expectedHash,
                approval.SnapshotHash,
                StringComparison.OrdinalIgnoreCase
            )
        )
            return new(
                ApprovalOperationOutcome.Conflict,
                Error: "Snapshot hash mismatch; fetch the latest approval."
            );
        if (_options.RequireDifferentApprover && !await DiffersFromCreatorAsync(work.Id, actor, ct))
            return new(
                ApprovalOperationOutcome.Forbidden,
                Error: "Approver must differ from the request creator."
            );
        if (RejectUndecidable(work, approval, verdict) is { } rejected)
            return rejected;

        ApplyDecision(work, approval, verdict);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return new(
                ApprovalOperationOutcome.Conflict,
                Error: "Concurrent approval state change."
            );
        }
        return new(ApprovalOperationOutcome.Ok, ToInfo(approval));
    }

    private async Task<bool> DiffersFromCreatorAsync(
        Guid workRequestId,
        string actor,
        CancellationToken ct
    )
    {
        var author = await _db
            .AuditEntries.AsNoTracking()
            .Where(x =>
                x.Action == AuditActions.WorkRequestCreate
                && x.TargetId == workRequestId.ToString("D")
            )
            .OrderByDescending(x => x.OccurredUtc)
            .Select(x => x.ActorId)
            .FirstOrDefaultAsync(ct);
        return !string.IsNullOrWhiteSpace(author) && author != actor;
    }

    /// <summary>Kiểm tra yêu cầu còn quyết định được không; trả kết quả từ chối (hoặc kết quả idempotent) hoặc null để tiếp tục.</summary>
    private static ApprovalOperationResult? RejectUndecidable(
        WorkRequest work,
        ApprovalRequest approval,
        Verdict verdict
    )
    {
        if (approval.Decision != ApprovalDecision.Pending)
        {
            if (
                approval.Decision
                    == (verdict.Approve ? ApprovalDecision.Approved : ApprovalDecision.Rejected)
                && approval.DecidedBy == verdict.Actor
            )
                return new(ApprovalOperationOutcome.Ok, ToInfo(approval));
            return new(ApprovalOperationOutcome.Conflict, Error: "Already decided.");
        }
        if (work.Status != WorkRequestStatus.AwaitingApproval)
            return new(
                ApprovalOperationOutcome.Conflict,
                Error: "WorkRequest is not awaiting approval."
            );
        if (DateTime.UtcNow >= approval.ExpiresUtc)
            return new(ApprovalOperationOutcome.Conflict, Error: "Approval deadline expired.");
        if (
            string.IsNullOrWhiteSpace(verdict.Actor)
            || verdict.Actor.Length > 200
            || verdict.Reason?.Length > 1000
        )
            return new(ApprovalOperationOutcome.Conflict, Error: "Invalid actor/reason.");
        return null;
    }

    /// <summary>Ghi quyết định lên approval và work request, kèm audit trong cùng DbContext (chưa lưu).</summary>
    private void ApplyDecision(WorkRequest work, ApprovalRequest approval, Verdict verdict)
    {
        approval.Decide(
            verdict.ExpectedHash,
            verdict.Actor,
            verdict.Approve,
            verdict.Reason,
            DateTime.UtcNow
        );
        if (verdict.Approve)
        {
            work.QueueAfterApproval();
            _outbox.Enqueue(
                new WorkRequestCreatedEvent(
                    Guid.NewGuid(),
                    DateTime.UtcNow,
                    verdict.CorrelationId,
                    work.Id,
                    work.Title,
                    work.TenantId,
                    work.ProjectId
                )
            );
        }
        else
            work.RejectApproval();

        // Fail closed: an approval must NEVER be committed without a durable audit entry.
        // Add directly to the same DbContext instead of a best-effort audit writer.
        _db.AuditEntries.Add(
            AuditEntry.Create(
                work.TenantId,
                DateTime.UtcNow,
                AuditActorTypes.ApiKey,
                verdict.Actor,
                verdict.Approve ? "approval.approved" : "approval.rejected",
                AuditTargetTypes.WorkRequest,
                work.Id.ToString("D"),
                AuditOutcome.Success,
                verdict.CorrelationId,
                System.Text.Json.JsonSerializer.Serialize(
                    new
                    {
                        approvalId = approval.Id,
                        stage = approval.Stage.ToString(),
                        hash = approval.SnapshotHash,
                        projectId = work.ProjectId,
                    }
                )
            )
        );
    }

    public async Task<int> ExpireDueAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var due = await _db
            .ApprovalRequests.Where(x =>
                x.Decision == ApprovalDecision.Pending && x.ExpiresUtc <= now
            )
            .OrderBy(x => x.ExpiresUtc)
            .Take(100)
            .ToListAsync(ct);
        var count = 0;
        foreach (var approval in due)
        {
            if (await ExpireAsync(approval, now, ct))
                count++;
        }
        if (count > 0)
            await _db.SaveChangesAsync(ct);
        return count;
    }

    private async Task<bool> ExpireAsync(
        ApprovalRequest approval,
        DateTime now,
        CancellationToken ct
    )
    {
        var work = await _db.WorkRequests.FirstOrDefaultAsync(
            x => x.Id == approval.WorkRequestId,
            ct
        );
        if (!approval.Expire(now))
            return false;
        if (work?.Status == WorkRequestStatus.AwaitingApproval)
            work.RejectApproval();
        _db.AuditEntries.Add(
            AuditEntry.Create(
                approval.TenantId,
                now,
                AuditActorTypes.System,
                "approval-reaper",
                "approval.expired",
                AuditTargetTypes.WorkRequest,
                approval.WorkRequestId.ToString("D"),
                AuditOutcome.Success,
                metadataJson: System.Text.Json.JsonSerializer.Serialize(
                    new
                    {
                        approvalId = approval.Id,
                        stage = approval.Stage.ToString(),
                        hash = approval.SnapshotHash,
                    }
                )
            )
        );
        return true;
    }

    private static ApprovalInfo ToInfo(ApprovalRequest a) =>
        new(
            a.Id,
            a.WorkRequestId,
            a.Stage,
            a.Decision,
            a.Snapshot,
            a.SnapshotHash,
            a.Reasons,
            a.ExpiresUtc,
            a.DecidedBy,
            a.DecidedUtc,
            a.DecisionReason
        );
}
