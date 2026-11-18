using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Schedules;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Cost;
using Hrm.Application.Features.Projects;
using Hrm.Contracts.Events;
using Hrm.Domain.Cost;
using Hrm.Domain.Schedules;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Pagination;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Schedules;

public sealed class EfScheduleStore(
    AppDbContext db,
    IScheduleEvaluator evaluator,
    IProjectPolicyProvider policies,
    IProjectGitHostResolver hosts,
    IProjectQuota quota,
    IOptions<CostOptions> cost,
    IEventOutbox outbox,
    IAuditLog audit,
    TimeProvider time,
    ICostBrakeGate brake
) : IScheduleStore
{
    private static readonly SemaphoreSlim InMemoryGate = new(1, 1);

    public async Task<IReadOnlyList<Schedule>> ListAsync(
        IReadOnlyList<Guid> projects,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        await db
            .Schedules.AsNoTracking()
            .Where(s => projects.Contains(s.ProjectId) && s.DeletedUtc == null)
            .OrderBy(s => s.Name)
            .ThenBy(s => s.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Schedule>> ListCursorAsync(
        IReadOnlyList<Guid> projects,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) =>
        await db
            .Schedules.AsNoTracking()
            .Where(s => projects.Contains(s.ProjectId) && s.DeletedUtc == null)
            .Seek(position)
            .ToArrayAsync(ct);

    public async Task<IReadOnlyList<ScheduleRun>> RunsCursorAsync(
        Guid id,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) =>
        await db
            .ScheduleRuns.AsNoTracking()
            .Where(s => s.ScheduleId == id)
            .Seek(position)
            .ToArrayAsync(ct);

    public Task<Schedule?> GetAsync(Guid id, CancellationToken ct) =>
        db.Schedules.FirstOrDefaultAsync(s => s.Id == id && s.DeletedUtc == null, ct);

    public async Task AddAsync(Schedule schedule, CancellationToken ct)
    {
        db.Schedules.Add(schedule);
        await SaveAsync(ct);
    }

    public async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ScheduleException(409, "Schedule changed; reload its revision.");
        }
    }

    public async Task<IReadOnlyList<ScheduleRun>> RunsAsync(
        Guid id,
        int skip,
        int take,
        CancellationToken ct
    ) =>
        await db
            .ScheduleRuns.AsNoTracking()
            .Where(r => r.ScheduleId == id)
            .OrderByDescending(r => r.CreatedUtc)
            .ThenBy(r => r.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> DueAsync(DateTime now, int take, CancellationToken ct) =>
        await db
            .Schedules.AsNoTracking()
            .Where(s =>
                s.Enabled && s.DeletedUtc == null && s.NextRunUtc <= now
                || db.ScheduleRuns.Any(r =>
                    r.ScheduleId == s.Id
                    && r.FinishedUtc == null
                    && r.WorkRequestId != null
                    && (
                        !db.WorkRequests.Any(w => w.Id == r.WorkRequestId)
                        || db.WorkRequests.Any(w =>
                            w.Id == r.WorkRequestId
                            && (
                                w.Status == WorkRequestStatus.Completed
                                || w.Status == WorkRequestStatus.Failed
                                || w.Status == WorkRequestStatus.Cancelled
                            )
                        )
                    )
                )
            )
            .OrderBy(s => s.NextRunUtc)
            .ThenBy(s => s.Id)
            .Select(s => s.Id)
            .Take(take)
            .ToListAsync(ct);

    public async Task<ScheduleRun?> FireAsync(
        Guid id,
        string? manualKey,
        string correlationId,
        CancellationToken ct
    )
    {
        IDbContextTransaction? transaction = null;
        var relational = db.Database.IsRelational();
        if (!relational)
            await InMemoryGate.WaitAsync(ct);
        try
        {
            if (relational)
            {
                transaction = await db.Database.BeginTransactionAsync(ct);
                await LockScheduleAsync(id, ct);
            }
            var schedule = await db.Schedules.SingleOrDefaultAsync(s => s.Id == id, ct);
            if (schedule == null)
                return null;
            // An API permission check may have tracked an older revision before waiting for the lock.
            await db.Entry(schedule).ReloadAsync(ct);
            var now = time.GetUtcNow().UtcDateTime;
            await ReconcileAsync(schedule, now, ct);
            var result =
                manualKey != null
                    ? await FireManualAsync(schedule, manualKey, new(now, correlationId), ct)
                    : await FireDueAsync(schedule, new(now, correlationId), ct);
            await SaveAsync(ct);
            if (transaction != null)
                await transaction.CommitAsync(ct);
            return result;
        }
        finally
        {
            if (transaction != null)
                await transaction.DisposeAsync();
            if (!relational)
                InMemoryGate.Release();
        }
    }

    private async Task LockScheduleAsync(Guid id, CancellationToken ct)
    {
        var lockKey = BitConverter.ToInt64(
            SHA256.HashData(Encoding.UTF8.GetBytes($"schedule/{id:N}")),
            0
        );
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({lockKey})",
            ct
        );
    }

    private Task<ScheduleRun?> FindRunAsync(Guid scheduleId, string key, CancellationToken ct) =>
        db.ScheduleRuns.SingleOrDefaultAsync(
            r => r.ScheduleId == scheduleId && r.TriggerKey == key,
            ct
        );

    /// <summary>Thời điểm hiện tại và correlation id của một lần kích hoạt.</summary>
    private readonly record struct Tick(DateTime Now, string CorrelationId);

    /// <summary>Kích hoạt thủ công, idempotent theo khoá do người gọi đưa vào.</summary>
    private async Task<ScheduleRun?> FireManualAsync(
        Schedule schedule,
        string manualKey,
        Tick tick,
        CancellationToken ct
    )
    {
        var key =
            "manual:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manualKey)));
        var existing = await FindRunAsync(schedule.Id, key, ct);
        if (existing != null)
            return existing;
        if (schedule.DeletedUtc != null)
            throw new ScheduleException(404, "Schedule not found.");
        return await TriggerAsync(
            new(schedule, key, "manual", tick.Now, tick.Now, tick.CorrelationId),
            ct
        );
    }

    /// <summary>Kích hoạt theo cron khi đến hạn, idempotent theo thời điểm đến hạn; trả null nếu chưa đến hạn.</summary>
    private async Task<ScheduleRun?> FireDueAsync(
        Schedule schedule,
        Tick tick,
        CancellationToken ct
    )
    {
        if (
            !schedule.Enabled
            || schedule.DeletedUtc != null
            || schedule.NextRunUtc is not { } due
            || due > tick.Now
        )
            return null;
        var key = "cron:" + due.Ticks.ToString(CultureInfo.InvariantCulture);
        var result =
            await FindRunAsync(schedule.Id, key, ct)
            ?? await TriggerAsync(
                new(schedule, key, "cron", due, tick.Now, tick.CorrelationId),
                ct
            );
        // Coalesce missed occurrences: one firing, then schedule strictly after current UTC time.
        schedule.Advance(
            due,
            schedule.Enabled
                ? evaluator.NextUtc(schedule.CronExpression, schedule.TimeZone, tick.Now)
                : null,
            tick.Now
        );
        return result;
    }

    private async Task ReconcileAsync(Schedule schedule, DateTime now, CancellationToken ct)
    {
        var pending = await db
            .ScheduleRuns.Where(r =>
                r.ScheduleId == schedule.Id && r.FinishedUtc == null && r.WorkRequestId != null
            )
            .OrderBy(r => r.CreatedUtc)
            .ThenBy(r => r.Id)
            .ToListAsync(ct);
        foreach (var run in pending)
        {
            var work = await db
                .WorkRequests.AsNoTracking()
                .SingleOrDefaultAsync(w => w.Id == run.WorkRequestId, ct);
            if (work != null && !work.IsTerminal)
                continue;
            var failed = work == null || work.Status != WorkRequestStatus.Completed;
            run.Finish(
                failed ? "Failed" : "Completed",
                work == null ? "RequestRemoved"
                    : failed ? work.Status.ToString()
                    : null,
                now
            );
            schedule.RecordResult(failed, now);
            audit.Append(
                new(
                    "schedule.result",
                    "Schedule",
                    schedule.Id.ToString("D"),
                    Metadata: new Dictionary<string, object?>
                    {
                        ["runId"] = run.Id,
                        ["outcome"] = run.Outcome,
                    },
                    TenantId: schedule.TenantId
                )
            );
        }
    }

    private async Task<bool> PreviousActiveAsync(Schedule schedule, CancellationToken ct)
    {
        var previous = await db
            .WorkRequests.Where(w =>
                w.ScheduleId == schedule.Id
                && (
                    w.Status != WorkRequestStatus.Completed
                        && w.Status != WorkRequestStatus.Failed
                        && w.Status != WorkRequestStatus.Cancelled
                    || w.PullRequestUrl != null
                        && w.PullRequestState != "closed"
                        && w.PullRequestState != "merged"
                )
            )
            .Take(2)
            .ToListAsync(ct);
        if (previous.Any(w => !w.IsTerminal))
            return true;
        foreach (var work in previous)
        {
            if (!cost.Value.Enabled || work.PullRequestNumber == null || work.RepoUrl == null)
                return true;
            try
            {
                var settings = await policies.GetEffectiveAsync(schedule.ProjectId, ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var state = await hosts
                    .Resolve(settings.GitProvider)
                    .GetPullRequestStateAsync(
                        work.RepoUrl,
                        work.PullRequestNumber.Value,
                        timeout.Token
                    );
                if (state is not ("closed" or "merged"))
                    return true;
                work.UpdatePullRequestState(state);
                audit.Append(
                    new(
                        "schedule.pull-request-closed",
                        "WorkRequest",
                        work.Id.ToString("D"),
                        TenantId: schedule.TenantId
                    )
                );
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return true;
            }
        }
        return false;
    }

    // Phanh chỉ tạm dừng lần kích hoạt theo lịch; chạy tay do người dùng chủ động vẫn được phép.
    private Task<bool> BrakedAsync(Schedule schedule, string trigger, CancellationToken ct) =>
        trigger == "cron"
            ? brake.BlocksAsync(
                schedule.TenantId,
                schedule.ProjectId,
                RunTriggerSources.Schedule,
                ct
            )
            : Task.FromResult(false);

    /// <summary>Một lần kích hoạt: lịch, khoá idempotent, loại (cron/manual), thời điểm đến hạn, hiện tại và correlation id.</summary>
    private sealed record Firing(
        Schedule Schedule,
        string Key,
        string Trigger,
        DateTime Fired,
        DateTime Now,
        string CorrelationId
    );

    private async Task<ScheduleRun> TriggerAsync(Firing f, CancellationToken ct)
    {
        var (schedule, key, trigger, fired, now, correlationId) = f;
        var run = new ScheduleRun(schedule, key, trigger, fired, now);
        db.ScheduleRuns.Add(run);
        if (await SkipReasonAsync(f, run, ct) is { } skip)
            run.Finish("Skipped", skip, now);
        else
            await CreateScheduledRequestAsync(f, run, ct);
        if (trigger == "manual")
            schedule.Advance(now, schedule.NextRunUtc, now);
        audit.Append(
            new(
                "schedule.fire",
                "Schedule",
                schedule.Id.ToString("D"),
                Metadata: new Dictionary<string, object?>
                {
                    ["runId"] = run.Id,
                    ["workRequestId"] = run.WorkRequestId,
                    ["outcome"] = run.Outcome,
                    ["reason"] = run.Reason,
                },
                TenantId: schedule.TenantId,
                CorrelationId: correlationId
            )
        );
        return run;
    }

    /// <summary>Lý do bỏ qua lần chạy (tắt, lần trước còn hoạt động, vượt ngân sách tháng); null nếu được chạy.</summary>
    private async Task<string?> SkipReasonAsync(Firing f, ScheduleRun run, CancellationToken ct)
    {
        var schedule = f.Schedule;
        if (!schedule.Enabled)
            return "Disabled";
        if (await BrakedAsync(schedule, f.Trigger, ct))
            return "CostBrake";
        if (await PreviousActiveAsync(schedule, ct))
            return "PreviousRunOrPullRequestActive";
        if (
            await db
                .ScheduleRuns.Where(r =>
                    r.ScheduleId == schedule.Id && r.BudgetMonthUtc == run.BudgetMonthUtc
                )
                .SumAsync(r => r.BudgetCommittedUsd, ct) + schedule.MaxBudgetPerRun
            > schedule.MaxBudgetPerMonth
        )
            return "BudgetExceeded";
        var monthKey = FormattableString.Invariant($"{schedule.Id:N}/{run.BudgetMonthUtc:yyyy-MM}");
        var spent = await db
            .Budgets.AsNoTracking()
            .Where(b =>
                b.TenantId == schedule.TenantId
                && b.ProjectId == schedule.ProjectId
                && b.Scope == BudgetScope.ScheduleMonth
                && b.ScopeKey == monthKey
            )
            .Select(b => b.SpentUsd + b.ReservedUsd)
            .FirstOrDefaultAsync(ct);
        return spent + schedule.MaxBudgetPerRun > schedule.MaxBudgetPerMonth
            ? "BudgetExceeded"
            : null;
    }

    /// <summary>Tạo work request cho lần chạy; lỗi cấu hình/quota được ghi vào run thay vì ném ra ngoài.</summary>
    private async Task CreateScheduledRequestAsync(Firing f, ScheduleRun run, CancellationToken ct)
    {
        var (schedule, key, _, _, now, correlationId) = f;
        try
        {
            if (!cost.Value.Enabled)
                throw new ScheduleException(409, "CostTrackingDisabled");
            var project =
                await db.Projects.SingleOrDefaultAsync(
                    p => p.Id == schedule.ProjectId && p.TenantId == schedule.TenantId,
                    ct
                ) ?? throw new ScheduleException(409, "ProjectUnavailable");
            var settings = await policies.GetEffectiveAsync(project.Id, ct);
            if (!settings.OpenPullRequest || string.IsNullOrWhiteSpace(settings.GitProvider))
                throw new ScheduleException(409, "PullRequestPublishingRequired");
            await quota.EnsureCanCreateAsync(project, ct);
            var request = new WorkRequest(
                Guid.NewGuid(),
                schedule.TenantId,
                schedule.ProjectId,
                "[scheduled] " + schedule.Name,
                schedule.RequestTemplate,
                schedule.RepoUrl,
                schedule.Branch,
                "implement",
                $"scheduled:{schedule.Id:N}:{key}"
            );
            request.AttachSchedule(schedule, run);
            run.AttachRequest(request.Id, schedule.MaxBudgetPerRun);
            db.WorkRequests.Add(request);
            audit.Append(
                new(
                    AuditActions.WorkRequestCreate,
                    AuditTargetTypes.WorkRequest,
                    request.Id.ToString("D"),
                    Metadata: new Dictionary<string, object?>
                    {
                        ["projectId"] = schedule.ProjectId,
                        ["scheduleId"] = schedule.Id,
                    },
                    TenantId: schedule.TenantId,
                    CorrelationId: correlationId
                )
            );
            outbox.Enqueue(
                new WorkRequestCreatedEvent(
                    Guid.NewGuid(),
                    now,
                    correlationId,
                    request.Id,
                    request.Title,
                    schedule.TenantId,
                    schedule.ProjectId
                )
                {
                    TriggerSource = RunTriggerSources.Schedule,
                }
            );
        }
        catch (QuotaExceededException)
        {
            run.Finish("Skipped", "ProjectQuotaExceeded", now);
        }
        catch (Exception ex)
            when (ex
                    is ScheduleException
                        or ProjectConfigurationException
                        or ProjectNotFoundException
            )
        {
            run.Finish(
                "Failed",
                ex is ScheduleException s ? s.Message : "InvalidProjectConfiguration",
                now
            );
            schedule.RecordResult(true, now);
        }
    }
}
