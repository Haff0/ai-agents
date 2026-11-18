using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Audit;
using Hrm.Domain.Audit;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

/// <summary>
/// Phanh chi phí theo project × nguồn: kích hoạt từ cảnh báo bất thường mức cao theo nguồn, chặn việc mới ở
/// các cổng của lịch/chat/nạp issue, mở lại bằng người có quyền. Không đọc DB khi tắt; không đụng tới Budget.
/// </summary>
public sealed class EfCostBrakeService(
    AppDbContext db,
    ITenantContext tenant,
    IOptions<CostBrakeOptions> options,
    TimeProvider clock,
    ILogger<EfCostBrakeService> logger
) : ICostBrakeService, ICostBrakeGate
{
    private const int HistoryLimit = 200;
    private CostBrakeOptions Options => options.Value;

    public async Task<bool> BlocksAsync(
        Guid tenantId,
        Guid projectId,
        string source,
        CancellationToken ct
    )
    {
        // Mặc định tắt: không truy vấn gì, hành vi cũ giữ nguyên hoàn toàn.
        if (!Options.Enabled || !CostBrakeSources.IsBrakeable(source))
            return false;
        return await db
            .CostBrakes.AsNoTracking()
            .AnyAsync(
                b =>
                    b.TenantId == tenantId
                    && b.ProjectId == projectId
                    && b.Source == source
                    && b.State == CostBrakeStates.Tripped
                    && b.Mode == CostBrakeModes.Enforce,
                ct
            );
    }

    public async Task<int> EvaluateProjectAsync(Guid tenantId, Guid projectId, CancellationToken ct)
    {
        if (!Options.Enabled)
            return 0;
        var now = clock.GetUtcNow().UtcDateTime;
        var alerts = await NewestSourceAlertsAsync(tenantId, projectId, now, ct);
        if (alerts.Count == 0)
            return 0;
        var history = await ReadHistoryAsync(tenantId, projectId, ct);
        var trips = alerts.Where(alert => ShouldTrip(alert, history)).ToList();
        foreach (var alert in trips)
            StageTrip(tenantId, projectId, alert, now);
        return await SaveTripsAsync(trips.Count, ct);
    }

    private sealed record SourceAlert(Guid AlertId, string Source, DateTime CreatedUtc);

    private async Task<List<SourceAlert>> NewestSourceAlertsAsync(
        Guid tenantId,
        Guid projectId,
        DateTime now,
        CancellationToken ct
    )
    {
        var since = now.AddMinutes(-Options.TripWindowMinutes);
        var severities = SeveritiesAtLeast(Options.MinSeverity);
        var rows = await (
            from a in db.CostAnomalyAlerts.AsNoTracking()
            where
                a.TenantId == tenantId
                && a.ProjectId == projectId
                && a.Rule == CostAnomalyRules.SourceSpend
                && severities.Contains(a.Severity)
                && a.CreatedUtc >= since
            join l in db.CostAlertLifecycles.AsNoTracking() on a.Id equals l.AlertId into ls
            from l in ls.Where(x => x.TenantId == tenantId).DefaultIfEmpty()
            // Chỉ cảnh báo còn mở: đã xác nhận, giải quyết hay đang snooze nghĩa là người vận hành đã xử lý.
            where
                l == null
                || l.State == CostAlertStates.Open
                || (l.State == CostAlertStates.Snoozed && l.SnoozedUntilUtc <= now)
            select new SourceAlert(a.Id, a.SubjectKey, a.CreatedUtc)
        ).ToListAsync(ct);
        return rows.Where(row => CostBrakeSources.IsBrakeable(row.Source))
            .GroupBy(row => row.Source)
            .Select(group =>
                group.OrderByDescending(r => r.CreatedUtc).ThenBy(r => r.AlertId).First()
            )
            .OrderBy(row => row.Source, StringComparer.Ordinal)
            .ToList();
    }

    private static string[] SeveritiesAtLeast(string min) =>
        min == CostAnomalySeverities.Warning
            ? [CostAnomalySeverities.Warning, CostAnomalySeverities.Critical]
            : [CostAnomalySeverities.Critical];

    private Task<List<CostBrake>> ReadHistoryAsync(
        Guid tenantId,
        Guid projectId,
        CancellationToken ct
    ) =>
        db
            .CostBrakes.AsNoTracking()
            .Where(b => b.TenantId == tenantId && b.ProjectId == projectId)
            .OrderByDescending(b => b.TrippedUtc)
            .Take(HistoryLimit)
            .ToListAsync(ct);

    // Không trip lại khi đang có phanh hoặc cảnh báo có trước lần mở lại gần nhất của nguồn đó.
    private static bool ShouldTrip(SourceAlert alert, List<CostBrake> history)
    {
        var ofSource = history.Where(b => b.Source == alert.Source).ToList();
        if (ofSource.Any(b => b.State == CostBrakeStates.Tripped))
            return false;
        var lastRelease = ofSource.Max(b => b.ReleasedUtc);
        return lastRelease is null || alert.CreatedUtc > lastRelease;
    }

    private void StageTrip(Guid tenantId, Guid projectId, SourceAlert alert, DateTime now)
    {
        var brake = CostBrake.Trip(
            new(
                tenantId,
                projectId,
                alert.Source,
                Options.EffectiveMode,
                "anomaly:" + CostAnomalyRules.SourceSpend,
                alert.AlertId
            ),
            now
        );
        db.CostBrakes.Add(brake);
        db.AuditEntries.Add(
            Audit(
                brake,
                AuditActorTypes.System,
                "cost-brake",
                "cost.brake.tripped",
                new Dictionary<string, object?>
                {
                    ["projectId"] = projectId,
                    ["source"] = brake.Source,
                    ["mode"] = brake.Mode,
                    ["alertId"] = alert.AlertId,
                }
            )
        );
    }

    private async Task<int> SaveTripsAsync(int staged, CancellationToken ct)
    {
        if (staged == 0)
            return 0;
        try
        {
            await db.SaveChangesAsync(ct);
            return staged;
        }
        catch (DbUpdateException)
        {
            // Worker khác đã trip cùng nguồn trước (unique một phanh tripped mỗi nguồn): bỏ lượt này.
            logger.LogWarning("Cost brake trip lost a race; the other writer's brake stands.");
            db.ChangeTracker.Clear();
            return 0;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    public async Task<IReadOnlyList<CostBrakeView>> ListAsync(Guid projectId, CancellationToken ct)
    {
        var tenantId = TenantId();
        var rows = await ReadHistoryAsync(tenantId, projectId, ct);
        return rows.Take(50).Select(ToView).ToList();
    }

    public async Task<CostBrakeView?> ReleaseAsync(
        Guid projectId,
        Guid brakeId,
        string actor,
        string? reason,
        CancellationToken ct
    )
    {
        var tenantId = TenantId();
        var brake = await db.CostBrakes.FirstOrDefaultAsync(
            b => b.TenantId == tenantId && b.ProjectId == projectId && b.Id == brakeId,
            ct
        );
        if (brake is null)
            return null;
        var now = clock.GetUtcNow().UtcDateTime;
        brake.Release(actor, reason, now);
        // Lý do là văn bản tự do nên không đưa vào audit.
        db.AuditEntries.Add(
            Audit(
                brake,
                AuditActorTypes.ApiKey,
                actor,
                "cost.brake.released",
                new Dictionary<string, object?>
                {
                    ["projectId"] = projectId,
                    ["source"] = brake.Source,
                    ["mode"] = brake.Mode,
                }
            )
        );
        await db.SaveChangesAsync(ct);
        var view = ToView(brake);
        db.ChangeTracker.Clear();
        return view;
    }

    private Guid TenantId() =>
        tenant.TenantId is { } id && !tenant.IsSystem
            ? id
            : throw new InvalidOperationException("Cost brakes require a non-system tenant scope.");

    private static AuditEntry Audit(
        CostBrake brake,
        string actorType,
        string actor,
        string action,
        Dictionary<string, object?> metadata
    ) =>
        AuditEntry.Create(
            brake.TenantId,
            brake.ReleasedUtc ?? brake.TrippedUtc,
            actorType,
            actor,
            action,
            "CostBrake",
            brake.Id.ToString("D"),
            AuditOutcome.Success,
            brake.Id.ToString("D"),
            AuditMetadataSanitizer.ToJson(metadata)
        );

    private static CostBrakeView ToView(CostBrake brake) =>
        new()
        {
            Id = brake.Id,
            ProjectId = brake.ProjectId,
            Source = brake.Source,
            Mode = brake.Mode,
            State = brake.State,
            Trigger = brake.Trigger,
            TriggerAlertId = brake.TriggerAlertId,
            TrippedUtc = brake.TrippedUtc,
            ReleasedUtc = brake.ReleasedUtc,
            ReleasedBy = brake.ReleasedBy,
            ReleaseReason = brake.ReleaseReason,
        };
}
