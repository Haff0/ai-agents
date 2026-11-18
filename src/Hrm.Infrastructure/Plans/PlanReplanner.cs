using System.Text.Json;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Plans;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Plans;

public sealed record ReplanOutcome(bool Ok, string? Error, IReadOnlyList<string> Diff)
{
    public static ReplanOutcome Fail(string error) => new(false, error, []);
}

/// <summary>
/// Chia lại khi package bị chặn (plan 055 phase 12). Tạo một <see cref="PlanRunDag"/> mới giữ NGUYÊN mọi package đã Accepted
/// và sửa phần còn lại bằng luật xác định: tăng tier một bậc, nới thời gian chờ và ghi lý do lần trước vào mô tả. PlanRun dừng ở
/// <c>AwaitingApproval</c>; không có gì chạy tiếp cho đến khi người duyệt đúng snapshot mới. Phiên bản cũ vẫn xem được.
/// </summary>
public sealed class PlanReplanner(
    AppDbContext db,
    PlanEstimator estimator,
    IProjectPolicyProvider policies,
    IOptions<DispatchOptions> dispatch,
    IOptions<PlanRunWorkerOptions> worker,
    IAuditLog audit,
    TimeProvider time
)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Thay đổi nằm trong unit of work của người gọi (chưa SaveChanges).</summary>
    public async Task<ReplanOutcome> ProposeAsync(
        PlanRun run,
        IReadOnlyList<PackageRun> rows,
        bool automatic,
        CancellationToken ct
    )
    {
        if (run.State is not (PlanRunState.Paused or PlanRunState.Running))
            return ReplanOutcome.Fail($"Cannot replan in state {run.State}.");
        if (run.ReplanCount >= Math.Clamp(worker.Value.MaxReplans, 0, 20))
            return ReplanOutcome.Fail("The replan limit for this plan run was reached.");

        var broken = rows.Where(r =>
                r.Attempts > 0
                && r.State
                    is PackageRunState.Failed
                        or PackageRunState.Rejected
                        or PackageRunState.Blocked
            )
            .Select(r => r.PackageId)
            .ToHashSet(StringComparer.Ordinal);
        if (broken.Count == 0)
            return ReplanOutcome.Fail("No failed, rejected or blocked package to replan.");

        var current = await db
            .PlanRunDags.AsNoTracking()
            .FirstAsync(d => d.PlanRunId == run.Id && d.Version == run.DagVersion, ct)
            .ConfigureAwait(false);
        var before = PlanDagJson.Deserialize(current.PackagesJson);
        var rowById = rows.ToDictionary(r => r.PackageId, StringComparer.Ordinal);
        var after = before
            .Select(p => broken.Contains(p.Id) ? Revise(p, rowById[p.Id]) : p)
            .ToList();

        var validation = DagValidator.Validate(after);
        var issues = validation.Issues.ToList();
        PlanEstimate? estimate = null;
        if (!validation.HasErrors)
        {
            try
            {
                var settings = await policies
                    .GetEffectiveAsync(run.ProjectId, ct)
                    .ConfigureAwait(false);
                estimate = await estimator
                    .EstimateAsync(
                        validation.Packages,
                        settings.ToRoutingPolicy(),
                        dispatch.Value.EffectiveMaxParallel,
                        run.ProjectId,
                        run.BudgetUsd,
                        run.MaxRuns,
                        ct
                    )
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is RoutingPolicyException or NoAvailableCliException)
            {
                issues.Add(
                    new PackageIssue(
                        IssueSeverity.Error,
                        PackageIssueCodes.InvalidField,
                        "No policy-approved routing is available for the revised DAG."
                    )
                );
            }
        }

        var now = time.GetUtcNow().UtcDateTime;
        var next = run.DagVersion + 1;
        var dag = PlanRunDag.Create(
            run.TenantId,
            run.Id,
            next,
            PlanDagJson.Serialize(validation.Packages),
            PlanRunMapping.IssuesJson(issues),
            PlanRunMapping.EstimateJson(estimate),
            PlanDagOrigin.Rules,
            now
        );
        var diff = Diff(before, validation.Packages);
        run.BeginReplan(next, now);
        run.ReleaseLease();
        db.PlanRunDags.Add(dag);
        await PlanRunEventWriter
            .AddAsync(
                db,
                run,
                "plan.replan.proposed",
                null,
                new
                {
                    dagVersion = next,
                    automatic,
                    changed = diff,
                },
                now,
                ct
            )
            .ConfigureAwait(false);
        audit.Append(
            new AuditRecord(
                AuditActions.PlanRunReplan,
                AuditTargetTypes.PlanRun,
                run.Id.ToString(),
                Metadata: new Dictionary<string, object?>
                {
                    ["projectId"] = run.ProjectId,
                    ["planId"] = run.PlanId,
                    ["dagVersion"] = next,
                    ["automatic"] = automatic,
                },
                TenantId: run.TenantId
            )
        );
        return new ReplanOutcome(true, null, diff);
    }

    private static WorkPackage Revise(WorkPackage p, PackageRun row)
    {
        var tier = Next(p.Tier);
        var reason = ReasonOf(row);
        var note =
            "\n\n# Ghi chú lần chạy trước (tự động)\n"
            + $"- Kết quả: {row.State} sau {row.Attempts} lượt.\n"
            + (reason is null ? "" : $"- Lý do: {reason}\n")
            + $"- Điều chỉnh: tier {p.Tier ?? "-"} -> {tier}, thời gian chờ {p.TimeoutMinutes} -> {Math.Min(WorkPackageParser.MaxTimeoutMinutes, p.TimeoutMinutes * 3 / 2)} phút.\n";
        return p with
        {
            Tier = tier,
            RoutingSource = "rule",
            TimeoutMinutes = Math.Min(
                WorkPackageParser.MaxTimeoutMinutes,
                p.TimeoutMinutes * 3 / 2
            ),
            Body = p.Body.Contains("# Ghi chú lần chạy trước", StringComparison.Ordinal)
                ? p.Body
                    + $"\n- Lần chạy tiếp theo: {row.State} sau {row.Attempts} lượt, tier {tier}.\n"
                : p.Body + note,
        };
    }

    private static string Next(string? tier) =>
        tier is { Length: 2 } && tier[0] == 'T' && char.IsDigit(tier[1])
            ? $"T{Math.Min(4, tier[1] - '0' + 1)}"
            : "T3";

    private static string? ReasonOf(PackageRun row)
    {
        if (row.ResultJson is null)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(row.ResultJson);
            return
                doc.RootElement.TryGetProperty("reason", out var r)
                && r.GetString() is { Length: > 0 } s
                ? SecretRedactor.Truncate(SecretRedactor.Redact(s), 300)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<string> Diff(
        IReadOnlyList<WorkPackage> before,
        IReadOnlyList<WorkPackage> after
    )
    {
        var old = before.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var diff = new List<string>();
        foreach (var p in after.OrderBy(p => p.Id, StringComparer.Ordinal))
            if (!old.TryGetValue(p.Id, out var o))
                diff.Add("+" + p.Id);
            else if (PlanDagJson.Serialize([o]) != PlanDagJson.Serialize([p]))
                diff.Add("~" + p.Id);
        diff.AddRange(
            old.Keys.Except(after.Select(p => p.Id))
                .Order(StringComparer.Ordinal)
                .Select(id => "-" + id)
        );
        return diff;
    }
}
