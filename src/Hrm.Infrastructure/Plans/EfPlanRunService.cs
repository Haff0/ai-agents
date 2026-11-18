using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Plans;
using Hrm.Application.Features.Projects;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hrm.Infrastructure.Plans;

/// <summary>
/// Tạo, xem, sửa DAG và duyệt PlanRun (plan 055 phase 8). Cổng duyệt theo cùng nguyên tắc của plan 021: duyệt đúng snapshot
/// (<c>ExpectedHash</c> sai → Conflict), người duyệt khác người tạo, sửa DAG sau khi gửi duyệt huỷ duyệt cũ.
/// Dịch vụ này không chạy AI nào.
/// </summary>
public sealed class EfPlanRunService(
    AppDbContext db,
    IPlanSource source,
    RuleBasedDecomposer decomposer,
    LlmDecomposerRefiner refiner,
    PlanEstimator estimator,
    IProjectPolicyProvider policies,
    IAuditLog audit,
    IOptions<DispatchOptions> dispatch,
    TimeProvider time,
    ITenantContext tenant,
    IMultiRepoAccess? multiRepo = null
) : IPlanRunService
{
    public async Task<PlanRunResult<PlanRunDetailDto>> CreateAsync(
        PlanRunProject project,
        CreatePlanRunRequest request,
        string actor,
        CancellationToken ct
    )
    {
        EffectiveProjectSettings settings;
        try
        {
            settings = await policies
                .GetEffectiveAsync(project.ProjectId, ct)
                .ConfigureAwait(false);
            PlanEstimator.ValidateBudget(
                request.BudgetUsd,
                request.MaxRuns,
                settings.MonthlyBudgetUsd
            );
        }
        catch (PlanBudgetException ex)
        {
            return Fail(PlanRunOutcome.Invalid, ex.Message);
        }
        catch (Exception ex) when (ex is ProjectConfigurationException or ProjectNotFoundException)
        {
            return Fail(PlanRunOutcome.Invalid, "Invalid project configuration.");
        }

        PlanDocument plan;
        try
        {
            plan = await source
                .LoadAsync(ToSourceRequest(project, request), ct)
                .ConfigureAwait(false);
        }
        catch (PlanSourceException ex)
        {
            return Fail(PlanRunOutcome.Invalid, $"{ex.Code}: {ex.Message}");
        }

        string? reposJson = null;
        if (request.Repos is { Count: > 0 } repos)
        {
            if (repos.Count > 8 || repos.Select(r => r.Alias).Distinct().Count() != repos.Count)
                return Fail(
                    PlanRunOutcome.Invalid,
                    "At most 8 repositories with unique aliases are allowed."
                );
            foreach (var repo in repos)
            {
                // Chỉ repo trong danh sách cho phép của project (plan 037); thiếu quyền → từ chối ngay lúc tạo.
                if (multiRepo is null)
                    return Fail(
                        PlanRunOutcome.Invalid,
                        "Multi-repository plan runs are not enabled."
                    );
                try
                {
                    multiRepo.Resolve(Tenant(), project.ProjectId, repo.RepoUrl);
                }
                catch (MultiRepoException)
                {
                    return Fail(
                        PlanRunOutcome.Invalid,
                        $"Repository '{repo.Alias}' is not allowed for this project."
                    );
                }
            }
            reposJson = System.Text.Json.JsonSerializer.Serialize(
                repos.ToDictionary(r => r.Alias, r => r.RepoUrl),
                PlanRunMapping.Json
            );
        }

        var now = time.GetUtcNow().UtcDateTime;
        var baseBranch = request.BaseBranch ?? request.Ref ?? project.DefaultBranch;
        var run = PlanRun.Create(
            Tenant(),
            project.ProjectId,
            plan.PlanId,
            plan.Kind,
            plan.Hash,
            plan.Ref,
            baseBranch,
            actor,
            request.BudgetUsd,
            request.MaxRuns,
            now
        );

        var decomposed = decomposer.Decompose(plan);
        var origin = PlanDagOrigin.Rules;
        var packages = decomposed.Packages;
        var issues = decomposed.Issues.ToList();
        if (decomposed.Ok && request.Refine)
        {
            var refined = await refiner.RefineAsync(plan, decomposed, ct).ConfigureAwait(false);
            packages = refined.Packages;
            origin = refined.Origin;
            issues.AddRange(refined.Issues);
        }

        var dag = await BuildDagAsync(run, 1, packages, issues, origin, settings, ct)
            .ConfigureAwait(false);
        run.SetRepos(reposJson);
        run.SetDagVersion(1, now);
        db.PlanRuns.Add(run);
        db.PlanRunDags.Add(dag);
        await PlanRunEventWriter
            .AddAsync(
                db,
                run,
                "plan.created",
                null,
                new
                {
                    dagVersion = 1,
                    packages = packages.Count,
                    origin = origin.ToString(),
                },
                now,
                ct
            )
            .ConfigureAwait(false);
        Audit(
            AuditActions.PlanRunCreate,
            run,
            new Dictionary<string, object?> { ["packages"] = packages.Count }
        );

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            return Fail(
                PlanRunOutcome.Conflict,
                "A plan run for this plan is already active in the project."
            );
        }
        return PlanRunResult<PlanRunDetailDto>.Ok(
            await DetailAsync(run, dag, ct).ConfigureAwait(false)
        );
    }

    public async Task<IReadOnlyList<PlanRunSummaryDto>> ListAsync(
        Guid projectId,
        int take,
        CancellationToken ct
    )
    {
        var rows = await db
            .PlanRuns.AsNoTracking()
            .Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc)
            .ThenBy(r => r.Id)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(PlanRunMapping.ToDto).ToList();
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> GetAsync(
        Guid projectId,
        Guid id,
        int? dagVersion,
        CancellationToken ct
    )
    {
        var run = await FindAsync(projectId, id, track: false, ct).ConfigureAwait(false);
        if (run is null)
            return Fail(PlanRunOutcome.NotFound, "Plan run not found.");
        var dag = await DagAsync(run, dagVersion ?? run.DagVersion, ct).ConfigureAwait(false);
        if (dag is null)
            return Fail(PlanRunOutcome.NotFound, "DAG version not found.");
        return PlanRunResult<PlanRunDetailDto>.Ok(
            await DetailAsync(run, dag, ct).ConfigureAwait(false)
        );
    }

    public async Task<PlanRunResult<PlanRunEventsPage>> ReadEventsAsync(
        Guid projectId,
        Guid id,
        long after,
        int take,
        CancellationToken ct
    )
    {
        var run = await FindAsync(projectId, id, track: false, ct).ConfigureAwait(false);
        if (run is null)
            return PlanRunResult<PlanRunEventsPage>.Fail(
                PlanRunOutcome.NotFound,
                "Plan run not found."
            );
        var rows = await db
            .PlanRunEvents.AsNoTracking()
            .Where(e => e.PlanRunId == id && e.Sequence > after)
            .OrderBy(e => e.Sequence)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return PlanRunResult<PlanRunEventsPage>.Ok(
            new PlanRunEventsPage(
                rows.Select(e => new PlanRunEventDto(
                        e.Sequence,
                        e.Kind,
                        e.PackageId,
                        e.DataJson,
                        e.CreatedUtc
                    ))
                    .ToList(),
                run.IsTerminal
            )
        );
    }

    public async Task<PlanRunResult<IReadOnlyList<PlanPackageFileDto>>> ExportPackagesAsync(
        Guid projectId,
        Guid id,
        int? dagVersion,
        CancellationToken ct
    )
    {
        var run = await FindAsync(projectId, id, track: false, ct).ConfigureAwait(false);
        if (run is null)
            return PlanRunResult<IReadOnlyList<PlanPackageFileDto>>.Fail(
                PlanRunOutcome.NotFound,
                "Plan run not found."
            );
        var dag = await DagAsync(run, dagVersion ?? run.DagVersion, ct).ConfigureAwait(false);
        if (dag is null)
            return PlanRunResult<IReadOnlyList<PlanPackageFileDto>>.Fail(
                PlanRunOutcome.NotFound,
                "DAG version not found."
            );
        // Cùng bộ ghi file với đường file-based nên hrm-worker dispatch đọc lại được bằng WorkPackageLoader.
        return PlanRunResult<IReadOnlyList<PlanPackageFileDto>>.Ok(
            PlanDagJson
                .Deserialize(dag.PackagesJson)
                .Select(p => new PlanPackageFileDto(
                    WorkPackageWriter.FileName(p),
                    WorkPackageWriter.Render(p)
                ))
                .ToList()
        );
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> ImportPackagesAsync(
        Guid projectId,
        Guid id,
        ImportPlanPackagesRequest request,
        string actor,
        CancellationToken ct
    )
    {
        var run = await FindAsync(projectId, id, track: false, ct).ConfigureAwait(false);
        if (run is null)
            return Fail(PlanRunOutcome.NotFound, "Plan run not found.");

        var packages = new List<WorkPackage>();
        var problems = new List<string>();
        foreach (var file in request.Files)
        {
            var parsed = WorkPackageParser.Parse(file.Content, file.Name, run.PlanId);
            if (!parsed.Ok)
                problems.AddRange(parsed.Issues.Where(i => i.IsError).Select(i => i.ToString()));
            else
                packages.Add(parsed.Package!);
        }
        if (problems.Count > 0)
            return Fail(
                PlanRunOutcome.Invalid,
                "Package files are invalid: " + string.Join("; ", problems.Take(5))
            );

        // Cùng đường kiểm, phiên bản và audit như sửa DAG trực tiếp.
        return await UpdateDagAsync(
                projectId,
                id,
                new UpdatePlanRunDagRequest(
                    request.ExpectedVersion,
                    packages.Select(PlanRunMapping.ToDto).ToList()
                ),
                actor,
                ct
            )
            .ConfigureAwait(false);
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> UpdateDagAsync(
        Guid projectId,
        Guid id,
        UpdatePlanRunDagRequest request,
        string actor,
        CancellationToken ct
    )
    {
        var run = await FindAsync(projectId, id, track: true, ct).ConfigureAwait(false);
        if (run is null)
            return Fail(PlanRunOutcome.NotFound, "Plan run not found.");
        if (!run.CanEditDag)
            return Fail(PlanRunOutcome.Conflict, $"The DAG cannot be edited in state {run.State}.");
        if (request.ExpectedVersion != run.DagVersion)
            return Fail(PlanRunOutcome.Conflict, "The DAG was changed by someone else; reload it.");

        var currentDag = await DagAsync(run, run.DagVersion, ct).ConfigureAwait(false);
        var before = currentDag is null
            ? new Dictionary<string, WorkPackage>()
            : PlanDagJson
                .Deserialize(currentDag.PackagesJson)
                .ToDictionary(p => p.Id, StringComparer.Ordinal);
        var packages = request
            .Packages.Select(p =>
                PlanRunMapping.ToPackage(p, run.PlanId, before.GetValueOrDefault(p.Id))
            )
            .ToList();
        if (
            run.ReplanCount > 0
            && await ChangesFinishedPackageAsync(run, request.Packages, ct).ConfigureAwait(false)
        )
            return Fail(
                PlanRunOutcome.Invalid,
                "Packages that already finished cannot be changed or removed after a replan."
            );
        if (packages.Any(p => !PackageRoles.IsKnown(p.Role)))
            return Fail(PlanRunOutcome.Invalid, "Unknown package role.");
        if (packages.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != packages.Count)
            return Fail(PlanRunOutcome.Invalid, "Package ids must be unique.");

        EffectiveProjectSettings settings;
        try
        {
            settings = await policies.GetEffectiveAsync(projectId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ProjectConfigurationException or ProjectNotFoundException)
        {
            return Fail(PlanRunOutcome.Invalid, "Invalid project configuration.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        var next = run.DagVersion + 1;
        var dag = await BuildDagAsync(run, next, packages, [], PlanDagOrigin.Human, settings, ct)
            .ConfigureAwait(false);
        run.SetDagVersion(next, now);
        db.PlanRunDags.Add(dag);
        await PlanRunEventWriter
            .AddAsync(
                db,
                run,
                "plan.dag.updated",
                null,
                new { dagVersion = next, by = "human" },
                now,
                ct
            )
            .ConfigureAwait(false);
        Audit(
            AuditActions.PlanRunDagUpdate,
            run,
            new Dictionary<string, object?> { ["dagVersion"] = next }
        );
        return await SaveAsync(run, dag, ct).ConfigureAwait(false);
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> ApproveAsync(
        Guid projectId,
        Guid id,
        string expectedHash,
        string actor,
        string? reason,
        CancellationToken ct
    )
    {
        var run = await FindAsync(projectId, id, track: true, ct).ConfigureAwait(false);
        if (run is null)
            return Fail(PlanRunOutcome.NotFound, "Plan run not found.");
        if (run.State is not (PlanRunState.Draft or PlanRunState.AwaitingApproval))
            return Fail(
                PlanRunOutcome.Conflict,
                $"The plan run is {run.State}; nothing to approve."
            );

        var dag = await DagAsync(run, run.DagVersion, ct).ConfigureAwait(false);
        if (dag is null)
            return Fail(PlanRunOutcome.Conflict, "The plan run has no DAG.");
        if (!string.Equals(dag.Hash, expectedHash, StringComparison.Ordinal))
            return Fail(
                PlanRunOutcome.Conflict,
                "The DAG changed since it was reviewed; reload it."
            );
        if (string.Equals(actor, run.CreatedBy, StringComparison.OrdinalIgnoreCase))
            return Fail(PlanRunOutcome.Forbidden, "The creator cannot approve their own plan run.");
        var blocking = PlanRunMapping.ToDto(dag).Issues.Where(i => i.Severity == "Error").ToList();
        if (blocking.Count > 0)
            return Fail(
                PlanRunOutcome.Conflict,
                "The DAG has blocking issues: "
                    + string.Join(", ", blocking.Select(i => i.Code).Distinct())
            );

        var now = time.GetUtcNow().UtcDateTime;
        if (run.State == PlanRunState.Draft)
            run.SubmitForApproval(now);
        run.Approve(actor, expectedHash, dag.Hash, now);

        // Một dòng PackageRun cho mỗi package chưa có (chia lại giữ nguyên dòng của package đã xong).
        var rows = await db
            .PackageRuns.Where(p => p.PlanRunId == run.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var current = PlanDagJson.Deserialize(dag.PackagesJson);
        IReadOnlyDictionary<string, WorkPackage>? previous = null;
        if (run.ReplanCount > 0)
        {
            var earlier = await db
                .PlanRunDags.AsNoTracking()
                .FirstOrDefaultAsync(d => d.PlanRunId == run.Id && d.Version == dag.Version - 1, ct)
                .ConfigureAwait(false);
            previous = earlier is null
                ? null
                : PlanDagJson
                    .Deserialize(earlier.PackagesJson)
                    .ToDictionary(p => p.Id, StringComparer.Ordinal);
        }

        foreach (var p in current)
        {
            var row = rows.FirstOrDefault(r => r.PackageId == p.Id);
            if (row is null)
                db.PackageRuns.Add(PackageRun.Create(run.TenantId, run.Id, p.Id, now));
            else if (
                previous is not null
                && row.State is not (PackageRunState.Accepted or PackageRunState.Skipped)
            )
            {
                // DAG chia lại được duyệt: package chưa xong chạy lại; package đổi định nghĩa bắt đầu lại từ 0 lượt.
                var changed =
                    !previous.TryGetValue(p.Id, out var old)
                    || PlanDagJson.Serialize([old]) != PlanDagJson.Serialize([p]);
                row.ResetForReplan(changed);
            }
        }

        await PlanRunEventWriter
            .AddAsync(
                db,
                run,
                "plan.approved",
                null,
                new { dagVersion = dag.Version, hash = dag.Hash },
                now,
                ct
            )
            .ConfigureAwait(false);
        Audit(
            AuditActions.PlanRunApprove,
            run,
            new Dictionary<string, object?> { ["dagVersion"] = dag.Version, ["hash"] = dag.Hash }
        );
        return await SaveAsync(run, dag, ct).ConfigureAwait(false);
    }

    public async Task<PlanRunResult<PlanRunDetailDto>> RejectAsync(
        Guid projectId,
        Guid id,
        string expectedHash,
        string actor,
        string? reason,
        CancellationToken ct
    )
    {
        var run = await FindAsync(projectId, id, track: true, ct).ConfigureAwait(false);
        if (run is null)
            return Fail(PlanRunOutcome.NotFound, "Plan run not found.");
        if (run.State is not (PlanRunState.AwaitingApproval or PlanRunState.Draft))
            return Fail(
                PlanRunOutcome.Conflict,
                $"The plan run is {run.State}; nothing to reject."
            );
        var dag = await DagAsync(run, run.DagVersion, ct).ConfigureAwait(false);
        if (dag is null || !string.Equals(dag.Hash, expectedHash, StringComparison.Ordinal))
            return Fail(
                PlanRunOutcome.Conflict,
                "The DAG changed since it was reviewed; reload it."
            );

        var now = time.GetUtcNow().UtcDateTime;
        if (run.State == PlanRunState.AwaitingApproval)
            run.Reject(now);
        await PlanRunEventWriter
            .AddAsync(db, run, "plan.rejected", null, new { dagVersion = dag.Version }, now, ct)
            .ConfigureAwait(false);
        Audit(
            AuditActions.PlanRunReject,
            run,
            new Dictionary<string, object?> { ["dagVersion"] = dag.Version }
        );
        return await SaveAsync(run, dag, ct).ConfigureAwait(false);
    }

    // ---------- helpers

    private async Task<PlanRunDag> BuildDagAsync(
        PlanRun run,
        int version,
        IReadOnlyList<WorkPackage> packages,
        List<PackageIssue> carried,
        PlanDagOrigin origin,
        EffectiveProjectSettings settings,
        CancellationToken ct
    )
    {
        var validation = DagValidator.Validate(
            packages,
            new DagValidatorOptions(
                KnownRepoAliases: PlanRunMapping
                    .ReposOf(run.ReposJson)
                    ?.Keys.ToHashSet(StringComparer.Ordinal)
            )
        );
        var issues = carried.Concat(validation.Issues).Distinct().ToList();
        PlanEstimate? estimate = null;
        if (!validation.HasErrors && validation.Packages.Count > 0)
        {
            try
            {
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
                        "No policy-approved routing is available for this DAG."
                    )
                );
            }
        }

        return PlanRunDag.Create(
            run.TenantId,
            run.Id,
            version,
            PlanDagJson.Serialize(validation.Packages),
            PlanRunMapping.IssuesJson(issues),
            PlanRunMapping.EstimateJson(estimate),
            origin,
            time.GetUtcNow().UtcDateTime
        );
    }

    /// <summary>true nếu bản sửa làm đổi hoặc bỏ một package đã Accepted/Skipped (sau chia lại chỉ phần chưa xong được sửa).</summary>
    private async Task<bool> ChangesFinishedPackageAsync(
        PlanRun run,
        IReadOnlyList<PlanPackageDto> submitted,
        CancellationToken ct
    )
    {
        var finished = await db
            .PackageRuns.AsNoTracking()
            .Where(p =>
                p.PlanRunId == run.Id
                && (p.State == PackageRunState.Accepted || p.State == PackageRunState.Skipped)
            )
            .Select(p => p.PackageId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (finished.Count == 0)
            return false;
        var current = await db
            .PlanRunDags.AsNoTracking()
            .FirstAsync(d => d.PlanRunId == run.Id && d.Version == run.DagVersion, ct)
            .ConfigureAwait(false);
        foreach (
            var stored in PlanDagJson
                .Deserialize(current.PackagesJson)
                .Where(p => finished.Contains(p.Id))
        )
        {
            var match = submitted.FirstOrDefault(p => p.Id == stored.Id);
            if (
                match is null
                || System.Text.Json.JsonSerializer.Serialize(
                    PlanRunMapping.ToDto(stored),
                    PlanRunMapping.Json
                ) != System.Text.Json.JsonSerializer.Serialize(match, PlanRunMapping.Json)
            )
                return true;
        }
        return false;
    }

    private async Task<PlanRunResult<PlanRunDetailDto>> SaveAsync(
        PlanRun run,
        PlanRunDag dag,
        CancellationToken ct
    )
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Fail(PlanRunOutcome.Conflict, "The plan run was changed concurrently; retry.");
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            return Fail(PlanRunOutcome.Conflict, "The plan run was changed concurrently; retry.");
        }
        return PlanRunResult<PlanRunDetailDto>.Ok(
            await DetailAsync(run, dag, ct).ConfigureAwait(false)
        );
    }

    private async Task<PlanRunDetailDto> DetailAsync(
        PlanRun run,
        PlanRunDag dag,
        CancellationToken ct
    )
    {
        var packages = await db
            .PackageRuns.AsNoTracking()
            .Where(p => p.PlanRunId == run.Id)
            .OrderBy(p => p.PackageId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return new PlanRunDetailDto(
            PlanRunMapping.ToDto(run),
            PlanRunMapping.ToDto(dag),
            packages.Select(PlanRunMapping.ToDto).ToList()
        );
    }

    private Task<PlanRun?> FindAsync(Guid projectId, Guid id, bool track, CancellationToken ct)
    {
        var query = track ? db.PlanRuns : db.PlanRuns.AsNoTracking();
        return query.FirstOrDefaultAsync(r => r.Id == id && r.ProjectId == projectId, ct);
    }

    private Task<PlanRunDag?> DagAsync(PlanRun run, int version, CancellationToken ct) =>
        db
            .PlanRunDags.AsNoTracking()
            .FirstOrDefaultAsync(d => d.PlanRunId == run.Id && d.Version == version, ct);

    private static PlanSourceRequest ToSourceRequest(
        PlanRunProject project,
        CreatePlanRunRequest r
    ) =>
        r.Source == "repo"
            ? new PlanSourceRequest(
                Hrm.Domain.Plans.PlanSourceKind.Repo,
                project.RepoUrl,
                r.Ref ?? project.DefaultBranch,
                r.PlanPath,
                AllowUnapproved: r.AllowUnapproved
            )
            : new PlanSourceRequest(
                Hrm.Domain.Plans.PlanSourceKind.Content,
                PlanId: r.PlanId,
                Content: r.Content,
                AllowUnapproved: r.AllowUnapproved
            );

    private Guid Tenant() =>
        tenant.TenantId ?? throw new InvalidOperationException("No tenant in scope.");

    private void Audit(string action, PlanRun run, Dictionary<string, object?> metadata)
    {
        metadata["projectId"] = run.ProjectId;
        metadata["planId"] = run.PlanId;
        audit.Append(
            new AuditRecord(
                action,
                AuditTargetTypes.PlanRun,
                run.Id.ToString(),
                Metadata: metadata,
                TenantId: run.TenantId
            )
        );
    }

    private static PlanRunResult<PlanRunDetailDto> Fail(PlanRunOutcome outcome, string error) =>
        PlanRunResult<PlanRunDetailDto>.Fail(outcome, error);
}
