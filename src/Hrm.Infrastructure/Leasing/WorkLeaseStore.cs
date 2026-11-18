using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Leasing;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Notifications;
using Hrm.Contracts.Events;
using Hrm.Domain.Audit;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Leasing;

/// <summary>
/// Lease trên bảng WorkRequests. Singleton, mỗi thao tác tạo phạm vi DI/DbContext riêng nên dùng được từ heartbeat
/// chạy song song với run. Gia hạn là UPDATE trực tiếp cột lease (không đổi <c>Version</c>) nên không gây xung đột
/// với lần lưu trạng thái cuối của run.
/// </summary>
public sealed class WorkLeaseStore : IWorkLeaseStore
{
    // Provider không quan hệ (InMemory) không có UPDATE có điều kiện: tuần tự hoá trong process.
    private static readonly SemaphoreSlim NonRelationalGate = new(1, 1);

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<WorkLeaseStore>? _logger;

    public WorkLeaseStore(
        IServiceScopeFactory scopes,
        TimeProvider? time = null,
        ILogger<WorkLeaseStore>? logger = null
    )
    {
        _scopes = scopes;
        _time = time ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>
    /// Phạm vi hệ thống: lease là việc của hạ tầng (heartbeat và reaper xuyên mọi tenant), không phải của một người gọi.
    /// Context tenant rỗng là fail-closed (không thấy dòng nào) nên phải đặt chế độ hệ thống TRƯỚC truy vấn đầu tiên.
    /// Quyền được giữ chặt bằng điều kiện chủ sở hữu lease (Renew) hoặc lease đã hết hạn (Reclaim).
    /// </summary>
    private IServiceScope CreateSystemScope()
    {
        var scope = _scopes.CreateScope();
        scope.ServiceProvider.GetService<ITenantContextAccessor>()?.SetSystem();
        return scope;
    }

    public async Task<bool> RenewAsync(
        Guid id,
        string owner,
        TimeSpan leaseDuration,
        CancellationToken ct
    )
    {
        using var scope = CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var expires = _time.GetUtcNow().UtcDateTime + leaseDuration;

        if (db.Database.IsRelational())
        {
            var updated = await db
                .WorkRequests.Where(x =>
                    x.Id == id
                    && x.LeaseOwner == owner
                    && (
                        x.Status == WorkRequestStatus.Running
                        || x.Status == WorkRequestStatus.Cancelling
                    )
                )
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseExpiresUtc, expires), ct);
            return updated == 1;
        }

        await NonRelationalGate.WaitAsync(ct);
        try
        {
            var w = await db.WorkRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (
                w is null
                || w.LeaseOwner != owner
                || w.Status is not (WorkRequestStatus.Running or WorkRequestStatus.Cancelling)
            )
                return false;

            var entry = db.Entry(w).Property(x => x.LeaseExpiresUtc);
            entry.CurrentValue = expires;
            entry.IsModified = true;
            await db.SaveChangesAsync(ct);
            return true;
        }
        finally
        {
            NonRelationalGate.Release();
        }
    }

    /// <summary>Phạm vi DI hệ thống dùng chung cho mọi request được thu hồi trong một lượt.</summary>
    private sealed record ReclaimScope(
        IServiceScope Scope,
        AppDbContext Db,
        IEventOutbox Outbox,
        IAuditLog? Audit,
        DateTime Now,
        int MaxAttempts
    );

    public async Task<IReadOnlyList<LeaseReclaim>> ReclaimExpiredAsync(
        int maxAttempts,
        int batchSize,
        CancellationToken ct
    )
    {
        using var scope = CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var reclaim = new ReclaimScope(
            scope,
            db,
            scope.ServiceProvider.GetRequiredService<IEventOutbox>(),
            scope.ServiceProvider.GetService<IAuditLog>(),
            _time.GetUtcNow().UtcDateTime,
            maxAttempts
        );

        var candidates = await db
            .WorkRequests.AsNoTracking()
            .Where(x =>
                (x.Status == WorkRequestStatus.Running || x.Status == WorkRequestStatus.Cancelling)
                && x.LeaseExpiresUtc != null
                && x.LeaseExpiresUtc < reclaim.Now
            )
            .OrderBy(x => x.LeaseExpiresUtc)
            .Select(x => x.Id)
            .Take(Math.Max(1, batchSize))
            .ToListAsync(ct);

        var results = new List<LeaseReclaim>();
        foreach (var id in candidates)
        {
            if (await ReclaimOneAsync(reclaim, id, ct) is { } reclaimed)
                results.Add(reclaimed);
        }
        return results;
    }

    /// <summary>Thu hồi một request có lease hết hạn; null nếu không còn tồn tại, chưa hết hạn, hoặc bên khác vừa đổi nó.</summary>
    private async Task<LeaseReclaim?> ReclaimOneAsync(ReclaimScope s, Guid id, CancellationToken ct)
    {
        var db = s.Db;
        var w = await db.WorkRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null)
            return null;

        var outcome = w.ExpireLease(s.Now, s.MaxAttempts);
        if (outcome == LeaseExpiryOutcome.NotExpired)
        {
            db.ChangeTracker.Clear();
            return null;
        }

        await StageSideEffectsAsync(s, w, outcome, ct);
        AuditReclaim(s, w, outcome);

        try
        {
            await db.SaveChangesAsync(ct);
            _logger?.LogWarning(
                "Thu hồi WorkRequest {Id} có lease hết hạn → {Outcome} (đã nhận chạy {Attempts} lần).",
                id,
                outcome,
                w.Attempts
            );
            return new LeaseReclaim(id, outcome, w.Attempts);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Bên khác (worker còn sống, reaper khác, API) vừa đổi request: để họ quyết định.
            db.ChangeTracker.Clear();
            return null;
        }
    }

    /// <summary>Sự kiện chạy lại, thông báo trạng thái cuối và việc fail các run mồ côi, cùng transaction với đổi trạng thái.</summary>
    private static async Task StageSideEffectsAsync(
        ReclaimScope s,
        WorkRequest w,
        LeaseExpiryOutcome outcome,
        CancellationToken ct
    )
    {
        if (outcome == LeaseExpiryOutcome.Requeued)
        {
            // Cùng transaction với việc đưa request về Queued: không bao giờ có request Queued mà thiếu sự kiện.
            s.Outbox.Enqueue(
                new WorkRequestCreatedEvent(
                    Guid.NewGuid(),
                    s.Now,
                    "lease-reaper",
                    w.Id,
                    w.Title,
                    w.TenantId,
                    w.ProjectId
                )
            );
        }

        if (outcome is LeaseExpiryOutcome.Failed or LeaseExpiryOutcome.Cancelled)
        {
            // Request chốt ở trạng thái cuối do reaper (không có Worker nào làm việc đó): vẫn phải thông báo (plan 020).
            await s
                .Scope.ServiceProvider.GetService<INotificationOutbox>()
                .NotifyTerminalAsync(w, "lease-reaper", ct);
        }

        var orphans = await s
            .Db.AgentRuns.Where(r =>
                r.WorkRequestId == w.Id
                && (
                    r.Status == AgentRunStatus.Running
                    || r.Status == AgentRunStatus.WaitingForProvider
                )
            )
            .ToListAsync(ct);
        foreach (var run in orphans)
            run.Fail("Worker mất lease (tiến trình chết hoặc mất kết nối); run bị bỏ.");
    }

    /// <summary>Audit (plan 025): thu hồi do hệ thống, cùng transaction với việc đổi trạng thái.</summary>
    private static void AuditReclaim(ReclaimScope s, WorkRequest w, LeaseExpiryOutcome outcome) =>
        s.Audit?.Append(
            new AuditRecord(
                outcome switch
                {
                    LeaseExpiryOutcome.Requeued => AuditActions.RunRequeued,
                    LeaseExpiryOutcome.Cancelled => AuditActions.RunCancelled,
                    _ => AuditActions.RunFailed,
                },
                AuditTargetTypes.WorkRequest,
                w.Id.ToString("D"),
                outcome == LeaseExpiryOutcome.Failed ? AuditOutcome.Failed : AuditOutcome.Success,
                new Dictionary<string, object?>
                {
                    ["reason"] = "lease_expired",
                    ["attempts"] = w.Attempts,
                    ["projectId"] = w.ProjectId,
                },
                TenantId: w.TenantId,
                Actor: AuditActor.System("lease-reaper")
            )
        );
}
