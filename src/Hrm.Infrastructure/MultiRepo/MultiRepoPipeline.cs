using System.Text.Json;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.MultiRepo;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Repositories;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Infrastructure.MultiRepo;

/// <summary>Durable repository DAG on the original WorkRequest. No already-accepted package is replayed on approval/resume.</summary>
public sealed class MultiRepoPipeline(
    AppDbContext db,
    RepoTargetResolver resolver,
    IMultiRepoAccess access,
    MultiRepoWorkspace workspaces,
    IPackageExecutor packages,
    CrossRepoContext context,
    IApprovalService approvals,
    IOptions<ApprovalOptions> approvalOptions,
    IProjectPolicyProvider policies,
    IIntegrationVerifier integration,
    IWorkspaceGit git
) : IMultiRepoPipeline
{
    public async Task<string> ExecuteAsync(WorkRequest parent, CancellationToken ct)
    {
        var run = await PrepareRunAsync(parent, ct);
        // Check every binding/credential before any paid invocation; one repo cannot borrow another repo's credential.
        foreach (var target in run.Targets)
        {
            using var credential = access.Enter(
                parent.TenantId,
                parent.ProjectId,
                target.RepoUrl,
                run.Analyze || target.Role == "readonly"
            );
        }
        await RequirePlanApprovalAsync(run, ct);
        await BlockInterruptedAsync(run, ct);
        await PinBasesAsync(run, ct);
        foreach (var target in run.Targets)
            await RunRepositoryAsync(run, target, ct);

        if (run.Rows.Any(r => r.State == "Blocked"))
            throw new MultiRepoException(
                "One or more repositories are blocked; no new PR set was published."
            );
        var writable = run
            .Targets.Select(t => run.Rows.Single(r => r.Alias == t.Alias))
            .Where(r => r.State != "ReadOnly")
            .ToArray();
        if (writable.Length == 0)
            return "Read-only analysis completed for " + run.Rows.Count + " repositories.";
        if (!run.Settings.OpenPullRequest)
            throw new MultiRepoException(
                "Multi-repository publication is disabled by project policy."
            );
        await ApproveBatchAsync(run, writable, ct);
        await PublishPullRequestsAsync(run, writable, ct);
        return "Linked repository PR set published. Merge in declared dependency order; PRs are not merged automatically.";
    }

    /// <summary>Mọi thứ của một lần chạy: WorkRequest cha, bộ repo đã khai báo và đã lưu, chính sách project và lệnh tích hợp.</summary>
    private sealed record MultiRun(
        WorkRequest Parent,
        IReadOnlyList<RepoTarget> Targets,
        List<WorkRequestRepo> Rows,
        EffectiveProjectSettings Settings,
        bool RequireApproval,
        bool Analyze,
        string[] Commands
    );

    private async Task<MultiRun> PrepareRunAsync(WorkRequest parent, CancellationToken ct)
    {
        if (parent.ReposJson is null || parent.PurgedAt is not null)
            throw new MultiRepoException("Missing repository declaration.");
        var targets = resolver.Resolve(
            parent.TenantId,
            parent.ProjectId,
            JsonSerializer.Deserialize<RepoTarget[]>(parent.ReposJson),
            null,
            null
        );
        var rows = await db
            .WorkRequestRepos.Where(r => r.WorkRequestId == parent.Id)
            .ToListAsync(ct);
        if (!StoredRowsMatch(targets, rows))
            throw new MultiRepoException("Stored repository declarations do not match.");
        var settings = await policies.GetEffectiveAsync(parent.ProjectId, ct);
        var requireApproval = approvalOptions.Value.Enabled || settings.RequireHumanApproval;
        var analyze = WorkRequestModes.Normalize(parent.Mode) == WorkRequestModes.Analyze;
        var commands =
            JsonSerializer.Deserialize<string[]>(parent.IntegrationCommandsJson ?? "[]") ?? [];
        if (commands.Length > 0)
            RepoVerificationContext.ValidateCommands(commands);
        return new MultiRun(parent, targets, rows, settings, requireApproval, analyze, commands);
    }

    private static bool StoredRowsMatch(
        IReadOnlyList<RepoTarget> targets,
        IReadOnlyList<WorkRequestRepo> rows
    ) =>
        rows.Count == targets.Count
        && !targets.Any(t =>
            !rows.Any(r =>
                r.Alias == t.Alias
                && r.RepoUrl == t.RepoUrl
                && r.Role == t.Role
                && r.BaseBranch == t.BaseBranch
                && r.DependsOnJson == JsonSerializer.Serialize(t.DependsOn ?? [])
            )
        );

    private async Task RequirePlanApprovalAsync(MultiRun run, CancellationToken ct)
    {
        var parent = run.Parent;
        if (!run.RequireApproval || await approvals.GetApprovedPlanAsync(parent.Id, ct) is not null)
            return;
        await approvals.RequestPlanAsync(
            parent,
            "Multi-repository DAG (merge in dependency order; no atomic merge):\n"
                + parent.Title
                + "\n"
                + parent.Description
                + "\n"
                + parent.ReposJson
                + "\nIntegration commands: "
                + parent.IntegrationCommandsJson,
            ct
        );
        throw new ApprovalPausedException();
    }

    private async Task BlockInterruptedAsync(MultiRun run, CancellationToken ct)
    {
        foreach (var row in run.Rows.Where(r => r.State == "Running"))
            row.Block("Previous execution was interrupted; manual retry required");
        await db.SaveChangesAsync(ct);
        if (run.Rows.Any(r => r.State == "Blocked"))
            throw new MultiRepoException("Repository execution needs a manual retry.");
    }

    /// <summary>Ghim commit gốc và quyền của từng repo trước khi chạy package đầu tiên.</summary>
    private async Task PinBasesAsync(MultiRun run, CancellationToken ct)
    {
        var parent = run.Parent;
        foreach (var target in run.Targets)
        {
            var row = run.Rows.Single(r => r.Alias == target.Alias);
            using var credential = access.Enter(
                parent.TenantId,
                parent.ProjectId,
                row.RepoUrl,
                run.Analyze || row.Role == "readonly"
            );
            await access
                .Host(parent.TenantId, parent.ProjectId, row.RepoUrl)
                .EnsureRepositoryAccessAsync(
                    row.RepoUrl,
                    !run.Analyze && row.Role != "readonly",
                    ct
                );
            if (row.BaseCommit is not null)
                continue;
            var workspace = await workspaces.OpenAsync(parent, row, row.BaseBranch, ct);
            try
            {
                var validation = await workspaces.CommandsAsync(
                    workspace,
                    access.Resolve(parent.TenantId, parent.ProjectId, row.RepoUrl),
                    ct
                );
                row.Pin(workspace.BaseCommit, JsonSerializer.Serialize(validation));
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                await workspaces.CleanupAsync(workspace);
            }
        }
    }

    private static bool IsDone(string state) => state is "Accepted" or "ReadOnly" or "Published";

    private async Task RunRepositoryAsync(MultiRun run, RepoTarget target, CancellationToken ct)
    {
        var parent = run.Parent;
        var row = run.Rows.Single(r => r.Alias == target.Alias);
        if (IsDone(row.State))
            return;
        if ((target.DependsOn ?? []).Any(a => !IsDone(run.Rows.Single(r => r.Alias == a).State)))
        {
            row.Block("A repository dependency did not pass verification");
            await db.SaveChangesAsync(ct);
            return;
        }
        ct.ThrowIfCancellationRequested();
        row.Begin();
        await db.SaveChangesAsync(ct);
        using var credential = access.Enter(
            parent.TenantId,
            parent.ProjectId,
            row.RepoUrl,
            run.Analyze || row.Role == "readonly"
        );
        using var lineage = RepoInvocationContext.Enter(
            new(parent.Id, row.Alias, access.CredentialVariables)
        );
        try
        {
            if (row.Role == "readonly" || run.Analyze)
                await AcceptReadOnlyAsync(parent, row, ct);
            else
                await ExecutePackageAsync(run, target, row, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (OperationCanceledException)
        {
            row.Block("Cancelled or lease lost; manual retry required");
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception)
        {
            row.Block("Repository execution unavailable; manual retry required");
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    private async Task AcceptReadOnlyAsync(
        WorkRequest parent,
        WorkRequestRepo row,
        CancellationToken ct
    )
    {
        var workspace = await workspaces.OpenAsync(parent, row, row.BaseCommit!, ct);
        try
        {
            row.Accept(
                workspace.BaseCommit,
                null,
                await workspaces.ReadOnlyContextAsync(workspace, row.Alias, ct),
                true
            );
        }
        finally
        {
            await workspaces.CleanupAsync(workspace);
        }
    }

    private async Task ExecutePackageAsync(
        MultiRun run,
        RepoTarget target,
        WorkRequestRepo row,
        CancellationToken ct
    )
    {
        var parent = run.Parent;
        var package = RepoPackage(run, target, row);
        var verification =
            JsonSerializer.Deserialize<string[]>(row.ValidationCommandsJson ?? "[]") ?? [];
        var outcome = await packages.ExecuteAsync(
            new(
                package,
                parent.Id,
                row.RepoUrl,
                row.BaseCommit!,
                TenantNamespaces.WorkspaceSegment(parent.TenantId, parent.ProjectId),
                run.Settings.ToRoutingPolicy(),
                new PlanRunBudget(12),
                parent.ProjectId,
                run.Settings.Guardrails,
                run.Settings.AllowNetwork,
                true,
                verification.SequenceEqual(MultiRepoWorkspace.DefaultCommands) ? null : verification
            ),
            ct
        );
        if (!outcome.IsAccepted)
        {
            row.Block("Package failed independent validation or review");
            return;
        }
        var artifact = await workspaces.ExtractAsync(parent, row, outcome, ct);
        row.Accept(
            artifact.BaseCommit,
            JsonSerializer.Serialize(artifact),
            context.FromPatch(row.Alias, artifact.Patch),
            false
        );
    }

    private WorkPackage RepoPackage(MultiRun run, RepoTarget target, WorkRequestRepo row)
    {
        var parent = run.Parent;
        var dependencyContext = context.ForDependencies(run.Rows, target.DependsOn ?? []);
        return new WorkPackage(
            "repo-" + row.Alias,
            "multi-" + parent.Id.ToString("N"),
            parent.Title + " (" + row.Alias + ")",
            "implementer",
            null,
            null,
            [],
            ["**"],
            [],
            $"ai/{parent.Id:N}/{row.Alias}",
            0,
            parent.Description
                + "\nThis package changes only repository "
                + row.Alias
                + ". Do not push, merge, read other host checkouts or change validation rules.\n"
                + UntrustedData.Wrap("Readonly dependency contracts:\n" + dependencyContext),
            RepoAlias: row.Alias
        );
    }

    /// <summary>Xác minh chéo bộ repo và, khi cần, dừng chờ người duyệt toàn bộ diff trước khi xuất bản.</summary>
    private async Task ApproveBatchAsync(
        MultiRun run,
        IReadOnlyList<WorkRequestRepo> writable,
        CancellationToken ct
    )
    {
        var parent = run.Parent;
        var payload = Batch(parent, run.Rows, writable);
        var approved = await approvals.GetApprovedDiffAsync(parent.Id, ct);
        if (approved is not null && !payload.SameArtifact(approved))
            throw new MultiRepoException(
                "Approved repository set differs from the retained artifacts."
            );
        if (approved is not null)
            return;

        await VerifySetAsync(parent, run.Rows, run.Commands, run.Settings, ct);
        if (!run.RequireApproval)
            return;
        await approvals.RequestDiffAsync(parent, payload, ["review_all_repository_diffs"], ct);
        throw new ApprovalPausedException();
    }

    private async Task PublishPullRequestsAsync(
        MultiRun run,
        IReadOnlyList<WorkRequestRepo> writable,
        CancellationToken ct
    )
    {
        var parent = run.Parent;
        var rows = run.Rows;
        foreach (var row in writable)
        {
            if (row.State == "Published")
                continue;
            ct.ThrowIfCancellationRequested();
            using var credential = access.Enter(parent.TenantId, parent.ProjectId, row.RepoUrl);
            var host = access.Host(parent.TenantId, parent.ProjectId, row.RepoUrl);
            await host.EnsureRepositoryAccessAsync(row.RepoUrl, true, ct);
            var workspace = await workspaces.PrepareAsync(parent, row, ct);
            try
            {
                row.RecordCommit(await workspaces.HeadAsync(workspace, ct));
                await db.SaveChangesAsync(ct);
                var pr = await host.PublishAsync(
                    new(
                        row.RepoUrl,
                        workspace.RepoPath,
                        $"ai/{parent.Id:N}/{row.Alias}",
                        row.BaseBranch,
                        parent.Title + " [" + row.Alias + "]",
                        Description(parent, row, rows)
                    ),
                    ct
                );
                row.Link(pr.Url, pr.Number, pr.State);
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                await workspaces.CleanupAsync(workspace);
            }
        }
        foreach (var row in writable)
        {
            using var credential = access.Enter(parent.TenantId, parent.ProjectId, row.RepoUrl);
            await access
                .Host(parent.TenantId, parent.ProjectId, row.RepoUrl)
                .UpdateLinkedPullRequestsAsync(
                    row.RepoUrl,
                    row.PullRequestNumber!.Value,
                    Description(parent, row, rows),
                    ct
                );
        }
        var primary = rows.Single(r => r.Role == "primary");
        if (primary.PullRequestUrl is null)
            return;
        parent.SetPullRequest(
            primary.PullRequestUrl,
            primary.PullRequestNumber!.Value,
            primary.PullRequestState
        );
        await db.SaveChangesAsync(ct);
    }

    private static DiffApprovalPayload Batch(
        WorkRequest parent,
        IReadOnlyList<WorkRequestRepo> allRows,
        IReadOnlyList<WorkRequestRepo> rows
    )
    {
        var diffs = rows.Select(r =>
            {
                var snapshot = JsonSerializer.Deserialize<DiffApprovalPayload>(r.Snapshot!)!;
                return new MultiRepoDiff(
                    r.Alias,
                    r.RepoUrl,
                    r.BaseBranch,
                    snapshot.BaseCommit,
                    snapshot.Patch,
                    snapshot.FilesScope ?? ["**"],
                    JsonSerializer.Deserialize<string[]>(r.ValidationCommandsJson ?? "[]")
                );
            })
            .ToArray();
        var first = diffs[0];
        return new(
            first.BaseCommit,
            first.Patch,
            "All repository artifacts reviewed together\n"
                + JsonSerializer.Serialize(
                    allRows
                        .OrderBy(r => r.Alias)
                        .Select(r => new
                        {
                            r.Alias,
                            r.RepoUrl,
                            r.BaseBranch,
                            r.BaseCommit,
                            r.Role,
                            r.DependsOnJson,
                            r.ValidationCommandsJson,
                        })
                )
                + "\nIntegration commands: "
                + parent.IntegrationCommandsJson
        )
        {
            IndependentReviewPassed = true,
            FilesScope = first.FilesScope,
            RepoDiffs = diffs,
        };
    }

    private static string Description(
        WorkRequest parent,
        WorkRequestRepo current,
        IReadOnlyList<WorkRequestRepo> rows
    ) =>
        $"HRM multi-repository request `{parent.Id:N}` — `{current.Alias}`.\n\nIndependent review and repository validation passed. Human review required before merging.\n\n"
        + "Recommended merge order follows the declared repository DAG; merges are not atomic.\n\n"
        + string.Join(
            "\n",
            rows.Where(r => r.Role != "readonly")
                .Select(r =>
                    r.PullRequestNumber is { } n
                        ? $"- Related: {GitHostPolicy.ParseGitHubRepository(r.RepoUrl).Slug}#{n} ({r.Alias}; depends on {r.DependsOnJson})"
                        : $"- Pending related PR: {r.Alias} ({GitHostPolicy.ParseGitHubRepository(r.RepoUrl).Slug})"
                )
        );

    private async Task VerifySetAsync(
        WorkRequest parent,
        IReadOnlyList<WorkRequestRepo> rows,
        IReadOnlyList<string> commands,
        EffectiveProjectSettings settings,
        CancellationToken ct
    )
    {
        if (commands.Count == 0)
            return;
        var opened = new List<(WorkRequestRepo Repo, AppWorkspace Workspace)>();
        try
        {
            foreach (var row in rows)
            {
                using var credential = access.Enter(
                    parent.TenantId,
                    parent.ProjectId,
                    row.RepoUrl,
                    row.State == "ReadOnly"
                );
                var workspace =
                    row.State == "ReadOnly"
                        ? await workspaces.OpenAsync(parent, row, row.BaseCommit!, ct)
                        : await workspaces.PrepareAsync(parent, row, ct, false);
                opened.Add((row, workspace));
            }
            var primary = opened.Single(w => w.Repo.Role == "primary");
            var before = await git.SnapshotAsync(primary.Workspace.Path, ct);
            using var verification = RepoVerificationContext.Enter(
                new(
                    settings.AllowNetwork,
                    opened
                        .Where(w => w.Repo.Alias != primary.Repo.Alias)
                        .Select(w => new SandboxMount(
                            w.Workspace.Path,
                            "/repos/" + w.Repo.Alias,
                            true
                        ))
                        .ToArray()
                )
            );
            var result = await integration.VerifyAsync(
                primary.Workspace.Path,
                commands,
                TimeSpan.FromMinutes(20),
                ct
            );
            if (!result.Passed || before != await git.SnapshotAsync(primary.Workspace.Path, ct))
                throw new MultiRepoException(
                    "Cross-repository verification failed or changed the reviewed artifact."
                );
        }
        finally
        {
            foreach (var item in opened.AsEnumerable().Reverse())
                await workspaces.CleanupAsync(item.Workspace);
        }
    }
}
