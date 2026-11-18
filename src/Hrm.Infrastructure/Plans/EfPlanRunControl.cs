using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Features.Plans;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Notifications;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Plans;

public sealed class EfPlanRunControl(
    AppDbContext db,
    PlanReplanner replanner,
    IAuditLog audit,
    IOptions<DispatchOptions> dispatch,
    TimeProvider time,
    INotificationOutbox? notifications = null
) : IPlanRunControl
{
    public async Task<PlanRunResult<PlanRunDetailDto>> PauseAsync(
        Guid projectId,
        Guid id,
        string actor,
        string? reason,
        CancellationToken ct
    )
    {
        var (run, rows, error) = await LoadAsync(projectId, id, ct).ConfigureAwait(false);
        if (run is null)
            return error!;
        if (run.State == PlanRunState.Paused)
            return await DetailAsync(run, ct).ConfigureAwait(false); // idempotent
        if (run.State != PlanRunState.Running)
            return Fail(
                PlanRunOutcome.Conflict,
                $"Only a running plan run can be paused (state {run.State})."
            );

        var now = time.GetUtcNow().UtcDateTime;
        run.Pause(
            "UserPaused" + (string.IsNullOrWhiteSpace(reason) ? "" : ": " + Short(reason)),
            now
        );
        await EventAsync(run, "plan.paused", null, new { by = "user" }, now, ct)
            .ConfigureAwait(false);
        Audit(AuditActions.PlanRunPause, run, null);
        return await SaveAsync(run, ct).ConfigureAwait(false);
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> ResumeAsync(
        Guid projectId,
        Guid id,
        string actor,
        CancellationToken ct
    )
    {
        var (run, rows, error) = await LoadAsync(projectId, id, ct).ConfigureAwait(false);
        if (run is null)
            return error!;
        if (run.State == PlanRunState.Running)
            return await DetailAsync(run, ct).ConfigureAwait(false); // idempotent
        if (run.State != PlanRunState.Paused)
            return Fail(
                PlanRunOutcome.Conflict,
                $"Only a paused plan run can be resumed (state {run.State})."
            );

        var now = time.GetUtcNow().UtcDateTime;
        // Worker vừa bị dừng có thể còn đang chốt trạng thái: chờ nó nhả lease để không chạy chồng.
        if (run.LeaseOwner is not null && run.LeaseExpiresUtc > now)
            return Fail(
                PlanRunOutcome.Conflict,
                "The plan run is still stopping; retry in a few seconds."
            );
        if (run.CostUsd >= run.BudgetUsd)
            return Fail(
                PlanRunOutcome.Conflict,
                "The plan run budget is exhausted; a new plan run with a higher budget is required."
            );

        run.Resume(now);
        await EventAsync(run, "plan.resumed", null, new { by = "user" }, now, ct)
            .ConfigureAwait(false);
        Audit(AuditActions.PlanRunResume, run, null);
        return await SaveAsync(run, ct).ConfigureAwait(false);
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> CancelAsync(
        Guid projectId,
        Guid id,
        string actor,
        string? reason,
        CancellationToken ct
    )
    {
        var (run, rows, error) = await LoadAsync(projectId, id, ct).ConfigureAwait(false);
        if (run is null)
            return error!;
        if (run.State == PlanRunState.Cancelled)
            return await DetailAsync(run, ct).ConfigureAwait(false); // idempotent
        if (run.IsTerminal)
            return Fail(PlanRunOutcome.Conflict, $"The plan run already ended ({run.State}).");

        var now = time.GetUtcNow().UtcDateTime;
        run.Cancel(now);
        // Package chưa xong không bao giờ chạy nữa; package đang chạy do Worker dừng khi thấy trạng thái đổi.
        foreach (var row in rows.Where(r => !r.IsFinal && r.State != PackageRunState.Running))
            row.Cancel(now);
        await EventAsync(run, "plan.cancelled", null, new { by = "user" }, now, ct)
            .ConfigureAwait(false);
        Audit(AuditActions.PlanRunCancel, run, null);
        var saved = await SaveAsync(run, ct).ConfigureAwait(false);
        if (saved.Outcome == PlanRunOutcome.Ok)
        {
            PlanRunMetrics.Transition("Cancelled");
            try
            {
                await PlanRunNotifier
                    .NotifyAsync(
                        db,
                        notifications,
                        run,
                        NotificationEventType.WorkRequestCancelled,
                        "cancelled",
                        ct
                    )
                    .ConfigureAwait(false);
            }
            catch (DbUpdateException) { }
        }
        return saved;
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> RetryPackageAsync(
        Guid projectId,
        Guid id,
        string packageId,
        string actor,
        CancellationToken ct
    )
    {
        var (run, rows, error) = await LoadAsync(projectId, id, ct).ConfigureAwait(false);
        if (run is null)
            return error!;
        var row = rows.FirstOrDefault(r => r.PackageId == packageId);
        if (row is null)
            return Fail(PlanRunOutcome.NotFound, "Package not found.");
        if (row.State == PackageRunState.Pending)
            return await DetailAsync(run, ct).ConfigureAwait(false); // idempotent
        if (run.State != PlanRunState.Paused)
            return Fail(
                PlanRunOutcome.Conflict,
                "Packages can only be retried while the plan run is paused."
            );
        if (
            row.State
            is not (
                PackageRunState.Failed
                or PackageRunState.Rejected
                or PackageRunState.Blocked
                or PackageRunState.Cancelled
            )
        )
            return Fail(
                PlanRunOutcome.Conflict,
                $"A package in state {row.State} cannot be retried."
            );
        if (row.Attempts >= dispatch.Value.EffectiveMaxRunsPerPackage)
            return Fail(
                PlanRunOutcome.Conflict,
                $"The package already used its {dispatch.Value.EffectiveMaxRunsPerPackage} allowed attempts; replan instead."
            );

        var now = time.GetUtcNow().UtcDateTime;
        var dag = await db
            .PlanRunDags.AsNoTracking()
            .FirstAsync(d => d.PlanRunId == run.Id && d.Version == run.DagVersion, ct)
            .ConfigureAwait(false);
        var graph = PlanDagJson.Deserialize(dag.PackagesJson);
        var requeued = new List<string>();
        // Package bị chặn/huỷ chỉ vì phụ thuộc vào package này cũng được xếp lại để cả nhánh chạy tiếp.
        foreach (
            var target in rows.Where(r =>
                r.PackageId == packageId || Depends(graph, r.PackageId, packageId)
            )
        )
            if (
                target.State
                is PackageRunState.Failed
                    or PackageRunState.Rejected
                    or PackageRunState.Blocked
                    or PackageRunState.Cancelled
            )
            {
                target.Requeue();
                requeued.Add(target.PackageId);
            }

        await EventAsync(
                run,
                "package.retried",
                packageId,
                new { requeued = requeued.Count },
                now,
                ct
            )
            .ConfigureAwait(false);
        Audit(AuditActions.PlanRunPackageRetry, run, packageId);
        if (
            run.PauseReason?.StartsWith("PackagesBlocked", StringComparison.Ordinal) == true
            && run.LeaseOwner is null
        )
            run.Resume(now);
        return await SaveAsync(run, ct).ConfigureAwait(false);
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> SkipPackageAsync(
        Guid projectId,
        Guid id,
        string packageId,
        string actor,
        CancellationToken ct
    )
    {
        var (run, rows, error) = await LoadAsync(projectId, id, ct).ConfigureAwait(false);
        if (run is null)
            return error!;
        var row = rows.FirstOrDefault(r => r.PackageId == packageId);
        if (row is null)
            return Fail(PlanRunOutcome.NotFound, "Package not found.");
        if (row.State == PackageRunState.Skipped)
            return await DetailAsync(run, ct).ConfigureAwait(false); // idempotent
        if (run.State != PlanRunState.Paused)
            return Fail(
                PlanRunOutcome.Conflict,
                "Packages can only be skipped while the plan run is paused."
            );
        if (row.State is PackageRunState.Accepted or PackageRunState.Running)
            return Fail(
                PlanRunOutcome.Conflict,
                $"A package in state {row.State} cannot be skipped."
            );

        var dag = await db
            .PlanRunDags.AsNoTracking()
            .FirstAsync(d => d.PlanRunId == run.Id && d.Version == run.DagVersion, ct)
            .ConfigureAwait(false);
        var graph = PlanDagJson.Deserialize(dag.PackagesJson);
        var open = graph
            .Where(p => p.DependsOn.Contains(packageId))
            .Select(p => p.Id)
            .Where(d =>
                rows.First(r => r.PackageId == d).State
                    is not (PackageRunState.Accepted or PackageRunState.Skipped)
            )
            .ToList();
        if (open.Count > 0)
            return Fail(
                PlanRunOutcome.Conflict,
                $"Other packages still depend on this one ({string.Join(", ", open)}); replan the DAG instead of skipping."
            );

        var now = time.GetUtcNow().UtcDateTime;
        row.Skip(now);
        await EventAsync(run, "package.skipped", packageId, null, now, ct).ConfigureAwait(false);
        Audit(AuditActions.PlanRunPackageSkip, run, packageId);
        if (
            run.PauseReason?.StartsWith("PackagesBlocked", StringComparison.Ordinal) == true
            && run.LeaseOwner is null
        )
            run.Resume(now);
        return await SaveAsync(run, ct).ConfigureAwait(false);
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> ReplanAsync(
        Guid projectId,
        Guid id,
        string actor,
        CancellationToken ct
    )
    {
        var (run, rows, error) = await LoadAsync(projectId, id, ct).ConfigureAwait(false);
        if (run is null)
            return error!;
        if (run.State != PlanRunState.Paused)
            return Fail(
                PlanRunOutcome.Conflict,
                $"A plan run can only be replanned while paused (state {run.State})."
            );
        var outcome = await replanner
            .ProposeAsync(run, rows, automatic: false, ct)
            .ConfigureAwait(false);
        if (!outcome.Ok)
            return Fail(PlanRunOutcome.Conflict, outcome.Error!);
        return await SaveAsync(run, ct).ConfigureAwait(false);
    }

    // ---------- helpers

    private static bool Depends(
        IReadOnlyList<Hrm.Application.Abstractions.Dispatch.WorkPackage> graph,
        string id,
        string on
    )
    {
        var byId = graph.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>([id]);
        while (stack.Count > 0 && byId.TryGetValue(stack.Pop(), out var p))
            foreach (var d in p.DependsOn)
            {
                if (d == on)
                    return true;
                if (seen.Add(d))
                    stack.Push(d);
            }
        return false;
    }

    private async Task<(
        PlanRun? Run,
        List<PackageRun> Rows,
        PlanRunResult<PlanRunDetailDto>? Error
    )> LoadAsync(Guid projectId, Guid id, CancellationToken ct)
    {
        var run = await db
            .PlanRuns.FirstOrDefaultAsync(r => r.Id == id && r.ProjectId == projectId, ct)
            .ConfigureAwait(false);
        if (run is null)
            return (null, [], Fail(PlanRunOutcome.NotFound, "Plan run not found."));
        var rows = await db
            .PackageRuns.Where(p => p.PlanRunId == id)
            .OrderBy(p => p.PackageId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return (run, rows, null);
    }

    private async Task<PlanRunResult<PlanRunDetailDto>> SaveAsync(PlanRun run, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Fail(PlanRunOutcome.Conflict, "The plan run was changed concurrently; retry.");
        }
        return await DetailAsync(run, ct).ConfigureAwait(false);
    }

    private async Task<PlanRunResult<PlanRunDetailDto>> DetailAsync(
        PlanRun run,
        CancellationToken ct
    )
    {
        var dag = await db
            .PlanRunDags.AsNoTracking()
            .FirstAsync(d => d.PlanRunId == run.Id && d.Version == run.DagVersion, ct)
            .ConfigureAwait(false);
        var packages = await db
            .PackageRuns.AsNoTracking()
            .Where(p => p.PlanRunId == run.Id)
            .OrderBy(p => p.PackageId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return PlanRunResult<PlanRunDetailDto>.Ok(
            new PlanRunDetailDto(
                PlanRunMapping.ToDto(run),
                PlanRunMapping.ToDto(dag),
                packages.Select(PlanRunMapping.ToDto).ToList()
            )
        );
    }

    private Task EventAsync(
        PlanRun run,
        string kind,
        string? packageId,
        object? data,
        DateTime now,
        CancellationToken ct
    ) => PlanRunEventWriter.AddAsync(db, run, kind, packageId, data, now, ct);

    private void Audit(string action, PlanRun run, string? packageId) =>
        audit.Append(
            new AuditRecord(
                action,
                AuditTargetTypes.PlanRun,
                run.Id.ToString(),
                Metadata: new Dictionary<string, object?>
                {
                    ["projectId"] = run.ProjectId,
                    ["planId"] = run.PlanId,
                    ["packageId"] = packageId,
                },
                TenantId: run.TenantId
            )
        );

    private static string Short(string text) => text.Length <= 200 ? text : text[..200];

    private static PlanRunResult<PlanRunDetailDto> Fail(PlanRunOutcome outcome, string error) =>
        PlanRunResult<PlanRunDetailDto>.Fail(outcome, error);
}
