using System.Globalization;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Audit;
using Hrm.Domain.Audit;
using Hrm.Domain.Cost;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Cost;

/// <summary>
/// Danh sách cảnh báo hợp nhất (ngưỡng, dự báo, bất thường), vòng đời, chính sách và dự báo theo project.
/// Chỉ làm việc trong tenant hiện tại; quyền project do bên gọi kiểm trước.
/// </summary>
public sealed class EfCostAlertService(
    AppDbContext db,
    ITenantContext tenant,
    ICostForecastService forecasts,
    IOptions<CostAlertOptions> options,
    TimeProvider clock
) : ICostAlertService
{
    // Các cảnh báo cùng CreatedUtc (một lần Save) phải nằm trọn trong lát đọc để con trỏ không bỏ sót.
    private const int TieSlack = 100;

    private CostAlertOptions Options => options.Value;
    private Guid TenantId =>
        tenant.TenantId is { } id && !tenant.IsSystem
            ? id
            : throw new InvalidOperationException("Cost alerts require a non-system tenant scope.");

    private sealed class RawAlert
    {
        public Guid Id { get; init; }
        public string Kind { get; init; } = "";
        public string Severity { get; init; } = "";
        public string Subject { get; init; } = "";
        public decimal Observed { get; init; }
        public decimal Reference { get; init; }
        public DateTime? PeriodStartUtc { get; init; }
        public DateTime CreatedUtc { get; init; }
        public string ExplainJson { get; init; } = "{}";
        public string? LState { get; init; }
        public DateTime? LSnoozedUntilUtc { get; init; }
        public string? LReason { get; init; }
        public string? LBy { get; init; }
        public DateTime? LChangedUtc { get; init; }
    }

    private readonly record struct Cursor(DateTime CreatedUtc, string IdN);

    public async Task<CostAlertPage> ListAsync(
        Guid projectId,
        CostAlertFilter filter,
        CancellationToken ct
    )
    {
        var take = ValidateFilter(filter);
        var cursor = ParseCursor(filter.Cursor);
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = new List<RawAlert>();
        foreach (var kind in KindsOf(filter))
            rows.AddRange(await ReadKindAsync(projectId, kind, new(filter, cursor, now), take, ct));
        var ordered = rows.OrderByDescending(r => r.CreatedUtc)
            .ThenByDescending(r => r.Id.ToString("N"), StringComparer.Ordinal)
            .Where(r => cursor is null || IsAfter(r, cursor.Value))
            .Take(take + 1)
            .ToList();
        var page = ordered.Take(take).Select(r => ToView(r, projectId, now)).ToList();
        return new(page, ordered.Count > take ? Encode(ordered[take - 1]) : null);
    }

    private sealed record KindQuery(CostAlertFilter Filter, Cursor? Cursor, DateTime NowUtc);

    private int ValidateFilter(CostAlertFilter filter)
    {
        var take = filter.Take ?? Options.DefaultPageSize;
        var invalid =
            take < 1
            || take > Options.MaxPageSize
            || (filter.Kind is not null && !CostAlertKinds.IsValid(filter.Kind))
            || (filter.State is not null && !CostAlertStates.IsValid(filter.State))
            || (filter.Severity is not null && !CostAnomalySeverities.IsValid(filter.Severity));
        return invalid ? throw new CostAlertRequestException(CostAlertErrors.InvalidFilter) : take;
    }

    private static IEnumerable<string> KindsOf(CostAlertFilter filter) =>
        filter.Kind is { } kind
            ? [kind]
            : [CostAlertKinds.Threshold, CostAlertKinds.Forecast, CostAlertKinds.Anomaly];

    private static Cursor? ParseCursor(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        var parts = text.Split('.');
        var ok =
            parts.Length == 2
            && long.TryParse(
                parts[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var ticks
            )
            && ticks > 0
            && ticks <= DateTime.MaxValue.Ticks
            && Guid.TryParseExact(parts[1], "N", out _);
        return ok
            ? new Cursor(
                new(long.Parse(parts[0], CultureInfo.InvariantCulture), DateTimeKind.Utc),
                parts[1]
            )
            : throw new CostAlertRequestException(CostAlertErrors.InvalidCursor);
    }

    private static string Encode(RawAlert row) =>
        FormattableString.Invariant($"{row.CreatedUtc.Ticks}.{row.Id:N}");

    private static bool IsAfter(RawAlert row, Cursor cursor) =>
        row.CreatedUtc < cursor.CreatedUtc
        || (
            row.CreatedUtc == cursor.CreatedUtc
            && string.CompareOrdinal(row.Id.ToString("N"), cursor.IdN) < 0
        );

    private async Task<List<RawAlert>> ReadKindAsync(
        Guid projectId,
        string kind,
        KindQuery query,
        int take,
        CancellationToken ct
    )
    {
        var source = Query(kind, projectId);
        if (query.Filter.Severity is { } severity)
            source = source.Where(r => r.Severity == severity);
        if (query.Cursor is { } cursor)
            source = source.Where(r => r.CreatedUtc <= cursor.CreatedUtc);
        source = FilterState(source, query.Filter.State, query.NowUtc);
        return await source
            .OrderByDescending(r => r.CreatedUtc)
            .ThenByDescending(r => r.Id)
            .Take(take + 1 + TieSlack)
            .ToListAsync(ct);
    }

    private static IQueryable<RawAlert> FilterState(
        IQueryable<RawAlert> source,
        string? state,
        DateTime now
    ) =>
        state switch
        {
            null => source,
            CostAlertStates.Open => source.Where(r =>
                r.LState == null
                || r.LState == CostAlertStates.Open
                || (r.LState == CostAlertStates.Snoozed && r.LSnoozedUntilUtc <= now)
            ),
            CostAlertStates.Snoozed => source.Where(r =>
                r.LState == CostAlertStates.Snoozed && r.LSnoozedUntilUtc > now
            ),
            _ => source.Where(r => r.LState == state),
        };

    private IQueryable<RawAlert> Query(string kind, Guid projectId)
    {
        var tenantId = TenantId;
        return kind switch
        {
            CostAlertKinds.Threshold => ThresholdQuery(tenantId, projectId),
            CostAlertKinds.Forecast => ForecastQuery(tenantId, projectId),
            _ => AnomalyQuery(tenantId, projectId),
        };
    }

    private IQueryable<RawAlert> ThresholdQuery(Guid tenantId, Guid projectId) =>
        from a in db.CostAlerts.AsNoTracking()
        where a.TenantId == tenantId && a.ProjectId == projectId
        join l in db.CostAlertLifecycles.AsNoTracking() on a.Id equals l.AlertId into ls
        from l in ls.Where(x => x.TenantId == tenantId).DefaultIfEmpty()
        select new RawAlert
        {
            Id = a.Id,
            Kind = CostAlertKinds.Threshold,
            Severity = a.Severity,
            Subject = a.ScopeKey,
            Observed = a.SpentUsd,
            Reference = a.LimitUsd,
            PeriodStartUtc = a.PeriodStartUtc,
            CreatedUtc = a.CreatedUtc,
            ExplainJson = a.ExplainJson,
            LState = l == null ? null : l.State,
            LSnoozedUntilUtc = l == null ? null : l.SnoozedUntilUtc,
            LReason = l == null ? null : l.Reason,
            LBy = l == null ? null : l.ChangedBy,
            LChangedUtc = l == null ? null : l.ChangedUtc,
        };

    private IQueryable<RawAlert> ForecastQuery(Guid tenantId, Guid projectId) =>
        from a in db.CostForecastAlerts.AsNoTracking()
        where a.TenantId == tenantId && a.ProjectId == projectId
        join l in db.CostAlertLifecycles.AsNoTracking() on a.Id equals l.AlertId into ls
        from l in ls.Where(x => x.TenantId == tenantId).DefaultIfEmpty()
        select new RawAlert
        {
            Id = a.Id,
            Kind = CostAlertKinds.Forecast,
            Severity = a.Severity,
            Subject = a.ScopeKey,
            Observed = a.ExpectedUsd,
            Reference = a.LimitUsd,
            PeriodStartUtc = a.PeriodStartUtc,
            CreatedUtc = a.CreatedUtc,
            ExplainJson = a.ExplainJson,
            LState = l == null ? null : l.State,
            LSnoozedUntilUtc = l == null ? null : l.SnoozedUntilUtc,
            LReason = l == null ? null : l.Reason,
            LBy = l == null ? null : l.ChangedBy,
            LChangedUtc = l == null ? null : l.ChangedUtc,
        };

    private IQueryable<RawAlert> AnomalyQuery(Guid tenantId, Guid projectId) =>
        from a in db.CostAnomalyAlerts.AsNoTracking()
        where a.TenantId == tenantId && a.ProjectId == projectId
        join l in db.CostAlertLifecycles.AsNoTracking() on a.Id equals l.AlertId into ls
        from l in ls.Where(x => x.TenantId == tenantId).DefaultIfEmpty()
        select new RawAlert
        {
            Id = a.Id,
            Kind = CostAlertKinds.Anomaly,
            Severity = a.Severity,
            Subject = a.Rule + ":" + a.SubjectKey,
            Observed = a.ObservedValue,
            Reference = a.BaselineValue,
            PeriodStartUtc = a.WindowStartUtc,
            CreatedUtc = a.CreatedUtc,
            ExplainJson = a.ExplainJson,
            LState = l == null ? null : l.State,
            LSnoozedUntilUtc = l == null ? null : l.SnoozedUntilUtc,
            LReason = l == null ? null : l.Reason,
            LBy = l == null ? null : l.ChangedBy,
            LChangedUtc = l == null ? null : l.ChangedUtc,
        };

    private static CostAlertView ToView(RawAlert row, Guid projectId, DateTime now)
    {
        var state = row.LState ?? CostAlertStates.Open;
        var expired = state == CostAlertStates.Snoozed && row.LSnoozedUntilUtc <= now;
        return new()
        {
            Id = row.Id,
            Kind = row.Kind,
            ProjectId = projectId,
            Severity = row.Severity,
            State = expired ? CostAlertStates.Open : state,
            Subject = row.Subject,
            Observed = row.Observed,
            Reference = row.Reference,
            PeriodStartUtc = row.PeriodStartUtc,
            CreatedUtc = row.CreatedUtc,
            SnoozedUntilUtc = expired ? null : row.LSnoozedUntilUtc,
            StateReason = row.LReason,
            StateChangedBy = row.LBy,
            StateChangedUtc = row.LChangedUtc,
            ExplainJson = row.ExplainJson,
        };
    }

    public async Task<CostAlertView?> TransitionAsync(
        Guid projectId,
        Guid alertId,
        CostAlertTransition transition,
        CancellationToken ct
    )
    {
        var kind = await FindKindAsync(projectId, alertId, ct);
        if (kind is null)
            return null;
        var now = clock.GetUtcNow().UtcDateTime;
        var lifecycle = await db.CostAlertLifecycles.FirstOrDefaultAsync(
            l => l.TenantId == TenantId && l.AlertId == alertId,
            ct
        );
        var isNew = lifecycle is null;
        lifecycle ??= CostAlertLifecycle.Open(TenantId, alertId, projectId, kind);
        lifecycle.Apply(transition, now, TimeSpan.FromDays(Options.MaxSnoozeDays));
        if (isNew)
            db.CostAlertLifecycles.Add(lifecycle);
        db.AuditEntries.Add(BuildTransitionAudit(lifecycle, now));
        await SaveAsync(isNew, ct);
        db.ChangeTracker.Clear();
        return await ReadOneAsync(projectId, kind, alertId, now, ct);
    }

    private async Task SaveAsync(bool created, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (created)
        {
            // Hai người xử lý cùng lúc một cảnh báo chưa có vòng đời: bên thua đọc lại rồi thử lại.
            db.ChangeTracker.Clear();
            throw new CostAlertRequestException(CostAlertErrors.Conflict);
        }
    }

    private async Task<string?> FindKindAsync(Guid projectId, Guid alertId, CancellationToken ct)
    {
        var tenantId = TenantId;
        if (
            await db
                .CostAlerts.AsNoTracking()
                .AnyAsync(
                    a => a.Id == alertId && a.TenantId == tenantId && a.ProjectId == projectId,
                    ct
                )
        )
            return CostAlertKinds.Threshold;
        if (
            await db
                .CostForecastAlerts.AsNoTracking()
                .AnyAsync(
                    a => a.Id == alertId && a.TenantId == tenantId && a.ProjectId == projectId,
                    ct
                )
        )
            return CostAlertKinds.Forecast;
        return await db
            .CostAnomalyAlerts.AsNoTracking()
            .AnyAsync(
                a => a.Id == alertId && a.TenantId == tenantId && a.ProjectId == projectId,
                ct
            )
            ? CostAlertKinds.Anomaly
            : null;
    }

    private async Task<CostAlertView?> ReadOneAsync(
        Guid projectId,
        string kind,
        Guid alertId,
        DateTime now,
        CancellationToken ct
    )
    {
        var row = await Query(kind, projectId).FirstOrDefaultAsync(r => r.Id == alertId, ct);
        return row is null ? null : ToView(row, projectId, now);
    }

    // Lý do là văn bản tự do của người dùng nên không đưa vào audit; chỉ lưu tham chiếu và trạng thái mới.
    private static AuditEntry BuildTransitionAudit(CostAlertLifecycle lifecycle, DateTime now) =>
        AuditEntry.Create(
            lifecycle.TenantId,
            now,
            AuditActorTypes.ApiKey,
            lifecycle.ChangedBy,
            "cost.alert." + lifecycle.State,
            "CostAlert",
            lifecycle.AlertId.ToString("D"),
            AuditOutcome.Success,
            lifecycle.AlertId.ToString("D"),
            AuditMetadataSanitizer.ToJson(
                new Dictionary<string, object?>
                {
                    ["projectId"] = lifecycle.ProjectId,
                    ["kind"] = lifecycle.Kind,
                    ["state"] = lifecycle.State,
                    ["snoozedUntilUtc"] = lifecycle.SnoozedUntilUtc,
                }
            )
        );

    public async Task<CostPolicyView> GetPolicyAsync(Guid projectId, CancellationToken ct)
    {
        var policies = await ReadPoliciesAsync(projectId, ct);
        var project = policies.FirstOrDefault(p => p.ProjectId == projectId);
        if (project is not null)
            return PolicyView(project, CostPolicySources.Project);
        var tenantDefault = policies.FirstOrDefault(p => p.ProjectId is null);
        return tenantDefault is not null
            ? PolicyView(tenantDefault, CostPolicySources.Tenant)
            : new(CostPolicySources.Default, true, [80, 100], null);
    }

    private async Task<List<CostPolicy>> ReadPoliciesAsync(Guid projectId, CancellationToken ct)
    {
        var tenantId = TenantId;
        return await db
            .CostPolicies.AsNoTracking()
            .Where(p => p.TenantId == tenantId && (p.ProjectId == projectId || p.ProjectId == null))
            .Take(3)
            .ToListAsync(ct);
    }

    private static CostPolicyView PolicyView(CostPolicy policy, string source) =>
        new(source, policy.Enabled, policy.GetThresholds(), policy.UpdatedUtc);

    public async Task<CostPolicyView> SetPolicyAsync(
        Guid projectId,
        CostPolicyUpdate update,
        string actor,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var definition = new CostPolicyDefinition(
            TenantId,
            projectId,
            update.Thresholds ?? [],
            update.Enabled
        );
        var policy = await db.CostPolicies.FirstOrDefaultAsync(
            p => p.TenantId == TenantId && p.ProjectId == projectId,
            ct
        );
        try
        {
            if (policy is null)
                db.CostPolicies.Add(policy = CostPolicy.Create(definition, now));
            else
                policy.Reconfigure(definition, now);
        }
        catch (ArgumentException)
        {
            throw new CostAlertRequestException(CostAlertErrors.InvalidPolicy);
        }
        db.AuditEntries.Add(BuildPolicyAudit(policy, actor, now));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return PolicyView(policy, CostPolicySources.Project);
    }

    private static AuditEntry BuildPolicyAudit(CostPolicy policy, string actor, DateTime now) =>
        AuditEntry.Create(
            policy.TenantId,
            now,
            AuditActorTypes.ApiKey,
            actor,
            "cost.policy.updated",
            "CostPolicy",
            policy.Id.ToString("D"),
            AuditOutcome.Success,
            policy.Id.ToString("D"),
            AuditMetadataSanitizer.ToJson(
                new Dictionary<string, object?>
                {
                    ["projectId"] = policy.ProjectId,
                    ["enabled"] = policy.Enabled,
                    ["thresholds"] = policy.Thresholds,
                }
            )
        );

    public async Task<IReadOnlyList<CostForecastView>> ForecastAsync(
        Guid projectId,
        CancellationToken ct
    )
    {
        var tenantId = TenantId;
        var now = clock.GetUtcNow().UtcDateTime;
        var budgets = await db
            .Budgets.AsNoTracking()
            .Where(b =>
                b.TenantId == tenantId
                && b.ProjectId == projectId
                && (b.Scope == BudgetScope.Day || b.Scope == BudgetScope.Month)
                && b.LimitUsd > 0
                && b.PeriodStartUtc <= now
                && b.PeriodEndUtc > now
            )
            .OrderBy(b => b.Scope)
            .ThenBy(b => b.ScopeKey)
            .Take(Options.MaxForecastBudgets)
            .ToListAsync(ct);
        var views = new List<CostForecastView>();
        foreach (var budget in budgets)
            views.Add(
                ToForecastView(
                    budget,
                    await forecasts.ForecastAsync(new(tenantId, budget.Id, now), ct)
                )
            );
        return views;
    }

    private static CostForecastView ToForecastView(Budget budget, CostForecastResult result) =>
        new()
        {
            BudgetId = budget.Id,
            Scope = budget.Scope.ToString(),
            ScopeKey = budget.ScopeKey,
            Status = result.Status.ToString(),
            InsufficientData = result.InsufficientData,
            Reasons = result.Reasons,
            LimitUsd = budget.LimitUsd,
            ObservedKnownUsd = result.ObservedKnownUsd,
            LowUsd = result.LowUsd,
            ExpectedUsd = result.ExpectedUsd,
            HighUsd = result.HighUsd,
            DailyBurnUsd = result.DailyBurnUsd,
            ExpectedExhaustionUtc = result.ExpectedExhaustionUtc,
            DataAsOfUtc = result.DataAsOfUtc,
            UnpricedRatio = result.UnpricedRatio,
            Algorithm = result.Algorithm,
            Lineage = result.Lineage,
        };
}
