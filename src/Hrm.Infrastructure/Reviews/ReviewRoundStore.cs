using System.Text.Json;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Reviews;
using Hrm.Domain.Audit;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Reviews;

/// <summary>One active round per parent; tenant filters, a transaction lock and unique indexes fence competing Workers.</summary>
public sealed class ReviewRoundStore : IReviewRoundService, IReviewRoundBudgetReader
{
    private static readonly SemaphoreSlim[] Gates = Enumerable
        .Range(0, 128)
        .Select(_ => new SemaphoreSlim(1))
        .ToArray();
    private readonly AppDbContext _db;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly ITenantContext _tenant;
    private readonly ApprovalOptions _approval;

    public ReviewRoundStore(
        AppDbContext db,
        DbContextOptions<AppDbContext> options,
        ITenantContext tenant,
        IOptions<ApprovalOptions> approval
    )
    {
        _db = db;
        _options = options;
        _tenant = tenant;
        _approval = approval.Value;
    }

    public Task<WorkRequest?> ParentAsync(Guid id, CancellationToken ct) =>
        _db.WorkRequests.SingleOrDefaultAsync(w => w.Id == id, ct);

    public async Task<IReadOnlySet<string>> KnownAsync(Guid id, CancellationToken ct) =>
        (
            await _db
                .ReviewReceipts.Where(r => r.WorkRequestId == id)
                .Select(r => r.Key)
                .ToListAsync(ct)
        ).ToHashSet(StringComparer.Ordinal);

    public Task<ReviewRound?> ActiveAsync(Guid id, CancellationToken ct) =>
        _db.ReviewRounds.SingleOrDefaultAsync(
            r => r.WorkRequestId == id && r.State != ReviewRoundState.Completed,
            ct
        );

    public Task<List<ReviewReceipt>> ReceiptsAsync(Guid id, Guid? roundId, CancellationToken ct) =>
        _db
            .ReviewReceipts.Where(r => r.WorkRequestId == id && r.RoundId == roundId)
            .ToListAsync(ct);

    public void Trace(ReviewRound round, string action) =>
        _db.AuditEntries.Add(
            AuditEntry.Create(
                round.TenantId,
                DateTime.UtcNow,
                AuditActorTypes.Worker,
                "review-follow-up",
                action,
                AuditTargetTypes.WorkRequest,
                round.WorkRequestId.ToString("D"),
                AuditOutcome.Success,
                metadataJson: JsonSerializer.Serialize(
                    new
                    {
                        roundId = round.Id,
                        round.Index,
                        round.SnapshotHash,
                        round.CommitSha,
                        round.Outcome,
                    }
                )
            )
        );

    public async Task<bool> ClaimDeliveryAsync(
        ReviewReceipt receipt,
        string owner,
        CancellationToken ct
    )
    {
        await _db.Entry(receipt).ReloadAsync(ct);
        if (!receipt.ClaimDelivery(owner, DateTime.UtcNow))
            return false;
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            await _db.Entry(receipt).ReloadAsync(ct);
            return false;
        }
    }

    public Task SaveAsync(CancellationToken ct) => _db.SaveChangesAsync(ct);

    public Task ReloadAsync(ReviewRound round, CancellationToken ct) =>
        _db.Entry(round).ReloadAsync(ct);

    /// <summary>Một lần nhận feedback mới: request cha, feedback đã thu, chính sách vòng và mốc thời gian.</summary>
    private sealed record Admission(
        WorkRequest Parent,
        CollectedReviewFeedback Feedback,
        FollowUpPolicy Policy,
        DateTime Now
    );

    public Task<ReviewRound?> AdmitAsync(
        WorkRequest parent,
        CollectedReviewFeedback feedback,
        FollowUpPolicy policy,
        CancellationToken ct
    ) => LockedAsync(parent.Id, () => AdmitLockedAsync(parent, feedback, policy, ct), ct);

    private async Task<ReviewRound?> AdmitLockedAsync(
        WorkRequest parent,
        CollectedReviewFeedback feedback,
        FollowUpPolicy policy,
        CancellationToken ct
    )
    {
        var active = await ActiveAsync(parent.Id, ct);
        if (active is not null)
            return active;
        // Re-read receipts inside the lock: the provider event may have been admitted by another Worker.
        var known = await KnownAsync(parent.Id, ct);
        var fresh = feedback.Items.Where(i => !known.Contains(i.Key)).ToArray();
        if (fresh.Length == 0)
            return null;
        var count = await _db.ReviewRounds.CountAsync(r => r.WorkRequestId == parent.Id, ct);
        var a = new Admission(parent, feedback, policy, DateTime.UtcNow);
        var chargeable = fresh
            .Where(f =>
                ReviewCommentClassifier.ApplyRules(f)?.Classification
                    is null
                        or ReviewFeedbackKind.Action
                        or ReviewFeedbackKind.CiFailure
            )
            .ToArray();
        var round =
            count < policy.MaxRounds && chargeable.Length > 0
                ? AddRound(a, chargeable, count + 1)
                : null;
        foreach (var item in fresh)
            AddReceipt(a, item, chargeable.Any(f => f.Key == item.Key) ? round?.Id : null, round);
        await _db.SaveChangesAsync(ct);
        return round;
    }

    private ReviewRound AddRound(Admission a, ReviewFeedback[] chargeable, int index)
    {
        var round = ReviewRound.Create(
            a.Parent.TenantId,
            a.Parent.Id,
            index,
            chargeable.Any(f => f.Kind == "check") ? "CiFailure" : "ReviewFix",
            a.Feedback.PullRequest.HeadBranch,
            a.Feedback.PullRequest.HeadSha,
            a.Feedback.PullRequest.BaseBranch,
            JsonSerializer.Serialize(chargeable),
            a.Policy.BudgetPerRoundUsd,
            a.Now
        );
        _db.ReviewRounds.Add(round);
        a.Parent.UpdatePullRequestState(
            a.Feedback.PullRequest.ChangesRequested ? "changes_requested" : "open"
        );
        return round;
    }

    /// <summary>Tạo receipt cho feedback và trả lời ngay nếu luật có sẵn hoặc đã hết số vòng.</summary>
    private void AddReceipt(Admission a, ReviewFeedback item, Guid? roundId, ReviewRound? round)
    {
        var receipt = ReviewReceipt.Create(
            a.Parent.TenantId,
            a.Parent.Id,
            roundId,
            item.Key,
            item.Kind,
            item.Id,
            item.ReplyTo,
            item.Actor,
            a.Now
        );
        var knownRule = ReviewCommentClassifier.ApplyRules(item);
        if (knownRule?.Classification == ReviewFeedbackKind.Acknowledgement)
            receipt.Respond(null);
        else if (knownRule?.Classification == ReviewFeedbackKind.Question)
            receipt.Respond(knownRule.Answer);
        else if (knownRule?.Classification == ReviewFeedbackKind.Infrastructure)
            receipt.Respond(
                "CI reports an infrastructure/runner failure. No code fix was attempted; a maintainer should inspect CI."
            );
        else if (round is null)
            receipt.Respond(
                "HRM has reached the review round limit. A maintainer must handle this feedback manually."
            );
        _db.ReviewReceipts.Add(receipt);
    }

    public Task<ReviewRound?> ClaimAsync(Guid parentId, string owner, CancellationToken ct) =>
        LockedAsync(
            parentId,
            async () =>
            {
                var round = await ActiveAsync(parentId, ct);
                if (round is null)
                    return null;
                // The admission query may have tracked an older version. Decisions made through the API win.
                await ReloadAsync(round, ct);
                round.ExpireApproval(DateTime.UtcNow);
                var claimed = round.Claim(owner, DateTime.UtcNow, TimeSpan.FromMinutes(2));
                await _db.SaveChangesAsync(ct);
                return claimed ? round : null;
            },
            ct
        );

    /// <summary>Heartbeat uses a fresh context and never changes Version; approval/cancel mutations still fence the owner.</summary>
    public async Task<bool> HeartbeatAsync(Guid id, string owner, CancellationToken ct)
    {
        await using var db = new AppDbContext(_options, _tenant);
        var now = DateTime.UtcNow;
        if (db.Database.IsRelational())
            return await db
                    .ReviewRounds.Where(r =>
                        r.Id == id
                        && r.LeaseOwner == owner
                        && r.LeaseExpiresUtc > now
                        && !r.CancelRequested
                        && r.State != ReviewRoundState.Completed
                    )
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(r => r.LeaseExpiresUtc, now.AddMinutes(2)),
                        ct
                    ) == 1;
        var round = await db.ReviewRounds.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (
            round is null
            || round.CancelRequested
            || round.LeaseOwner != owner
            || round.LeaseExpiresUtc <= now
        )
            return false;
        round.Renew(owner, now, TimeSpan.FromMinutes(2));
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<decimal?> CostAsync(Guid roundId, CancellationToken ct)
    {
        var rows = await _db
            .AgentRuns.Where(r => r.ReviewRoundId == roundId)
            .Select(r => r.CostUsd)
            .ToListAsync(ct);
        return rows.Any(c => c is null) ? null : rows.Sum(c => c ?? 0);
    }

    public async Task<decimal> ReadCapAsync(
        Guid tenantId,
        Guid projectId,
        Guid requestId,
        Guid roundId,
        CancellationToken ct
    )
    {
        if (_tenant.TenantId != tenantId || _tenant.IsSystem)
            throw new InvalidOperationException("Review budget requires a tenant-scoped owner.");
        var cap = await (
            from r in _db.ReviewRounds
            join w in _db.WorkRequests on r.WorkRequestId equals w.Id
            where
                r.Id == roundId
                && r.WorkRequestId == requestId
                && w.ProjectId == projectId
                && r.State == ReviewRoundState.Running
                && !r.CancelRequested
                && r.LeaseExpiresUtc > DateTime.UtcNow
            select (decimal?)r.BudgetUsd
        ).SingleOrDefaultAsync(ct);
        return cap
            ?? throw new InvalidOperationException(
                "Active review budget snapshot is missing or mismatched."
            );
    }

    public async Task<IReadOnlyList<ReviewRoundInfo>> ListAsync(
        Guid requestId,
        CancellationToken ct
    ) =>
        (
            await _db
                .ReviewRounds.AsNoTracking()
                .Where(r => r.WorkRequestId == requestId)
                .OrderBy(r => r.Index)
                .ToListAsync(ct)
        )
            .Select(r => Info(r))
            .ToArray();

    public async Task<ReviewRoundInfo?> GetAsync(Guid requestId, Guid roundId, CancellationToken ct)
    {
        var round = await _db
            .ReviewRounds.AsNoTracking()
            .SingleOrDefaultAsync(r => r.WorkRequestId == requestId && r.Id == roundId, ct);
        return round is null ? null : Info(round, true);
    }

    public async Task<ReviewDecisionResult> DecideAsync(
        Guid requestId,
        Guid roundId,
        string hash,
        string actor,
        bool approve,
        string correlationId,
        CancellationToken ct
    )
    {
        var round = await _db.ReviewRounds.SingleOrDefaultAsync(
            r => r.WorkRequestId == requestId && r.Id == roundId,
            ct
        );
        if (round is null)
            return new("NotFound");
        if (_approval.RequireDifferentApprover)
        {
            var creator = await _db
                .AuditEntries.Where(a =>
                    a.Action == AuditActions.WorkRequestCreate
                    && a.TargetId == requestId.ToString("D")
                )
                .OrderByDescending(a => a.OccurredUtc)
                .Select(a => a.ActorId)
                .FirstOrDefaultAsync(ct);
            if (string.IsNullOrWhiteSpace(creator) || creator == actor)
                return new("Forbidden");
        }
        var previousVersion = round.Version;
        if (
            round.CancelRequested
            || !round.Decide(hash.ToUpperInvariant(), actor, approve, DateTime.UtcNow)
        )
            return new("Conflict");
        if (round.Version == previousVersion)
            return new("Ok", Info(round));
        Audit(round, actor, approve ? "review.approved" : "review.rejected", correlationId);
        return await SaveDecisionAsync(round, ct);
    }

    public async Task<ReviewDecisionResult> CancelAsync(
        Guid requestId,
        Guid roundId,
        string actor,
        string correlationId,
        CancellationToken ct
    )
    {
        var round = await _db.ReviewRounds.SingleOrDefaultAsync(
            r => r.WorkRequestId == requestId && r.Id == roundId,
            ct
        );
        if (round is null)
            return new("NotFound");
        round.Cancel(DateTime.UtcNow);
        Audit(round, actor, "review.cancelled", correlationId);
        return await SaveDecisionAsync(round, ct);
    }

    private void Audit(ReviewRound round, string actor, string action, string correlationId) =>
        _db.AuditEntries.Add(
            AuditEntry.Create(
                round.TenantId,
                DateTime.UtcNow,
                AuditActorTypes.ApiKey,
                actor,
                action,
                AuditTargetTypes.WorkRequest,
                round.WorkRequestId.ToString("D"),
                AuditOutcome.Success,
                correlationId,
                JsonSerializer.Serialize(new { roundId = round.Id, hash = round.SnapshotHash })
            )
        );

    private async Task<ReviewDecisionResult> SaveDecisionAsync(
        ReviewRound round,
        CancellationToken ct
    )
    {
        try
        {
            await _db.SaveChangesAsync(ct);
            return new("Ok", Info(round));
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return new("Conflict");
        }
    }

    private static ReviewRoundInfo Info(ReviewRound r, bool snapshot = false) =>
        new(
            r.Id,
            r.Index,
            r.TriggerKind,
            r.State.ToString(),
            r.Outcome,
            r.HeadSha,
            r.CommitSha,
            r.BudgetUsd,
            r.CostUsd,
            r.SnapshotHash,
            r.ApprovedBy,
            r.ApprovalExpiresUtc,
            r.CreatedUtc,
            r.UpdatedUtc,
            snapshot ? r.Snapshot : null
        );

    private async Task<T> LockedAsync<T>(Guid id, Func<Task<T>> action, CancellationToken ct)
    {
        var gate = Gates[(uint)id.GetHashCode() % Gates.Length];
        await gate.WaitAsync(ct);
        try
        {
            await using var tx = _db.Database.IsNpgsql()
                ? await _db.Database.BeginTransactionAsync(ct)
                : null;
            if (tx is not null)
            {
                var key = BitConverter.ToInt64(id.ToByteArray(), 0);
                await _db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock({key})",
                    ct
                );
            }
            var result = await action();
            if (tx is not null)
                await tx.CommitAsync(ct);
            return result;
        }
        finally
        {
            gate.Release();
        }
    }
}
