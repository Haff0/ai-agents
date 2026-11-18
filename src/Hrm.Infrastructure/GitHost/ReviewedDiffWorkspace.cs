using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Security;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.GitHost;

public sealed class ReviewedDiffWorkspace(
    IWorkspaceProvisioner provisioner,
    IOptions<WorkspaceOptions> workspaceOptions,
    IOptions<DispatchOptions> dispatchOptions,
    ISecretScanner? scanner = null,
    IWorkspaceChangeGuard? changeGuard = null,
    IProjectPolicyProvider? projectPolicies = null,
    IApprovalService? approvals = null
) : IReviewedDiffWorkspace
{
    public async Task<Hrm.Application.Abstractions.Workspace.Workspace> PrepareAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        CancellationToken ct,
        bool commit = true
    )
    {
        RequireReviewableDiff(diff);
        var branch = BranchFor(request, diff);
        GitHostPolicy.ValidateSource(branch);
        // A distinct worktree ID keeps the original executor workspace intact until its own cleanup.
        var workspace = await provisioner.ProvisionAsync(
            new WorkspaceRequest(
                Guid.NewGuid(),
                request.RepoUrl,
                diff.BaseCommit,
                branch,
                TenantNamespaces.WorkspaceSegment(request.TenantId, request.ProjectId),
                OwnerWorkRequestId: request.Id
            ),
            ct
        );
        var temporary = Path.Combine(
            Path.GetTempPath(),
            "hrm-reviewed-publish-" + Guid.NewGuid().ToString("N")
        );
        try
        {
            Directory.CreateDirectory(temporary);
            if (
                !string.Equals(
                    workspace.BaseCommit,
                    diff.BaseCommit,
                    StringComparison.OrdinalIgnoreCase
                )
            )
                throw new InvalidOperationException(
                    "Publish workspace is not based on the reviewed commit."
                );
            var patchPath = Path.Combine(temporary, "reviewed.patch");
            await File.WriteAllTextAsync(patchPath, diff.Patch, ct);
            await Git(
                workspace.Path,
                ct,
                null,
                "apply",
                "--index",
                "--whitespace=nowarn",
                "--",
                patchPath
            );
            if (changeGuard is not null)
                await EnforcePolicyAsync(new(request, diff, commit), workspace, ct);
            if (commit)
                await CommitAsync(request, workspace, temporary, ct);
            return workspace;
        }
        catch
        {
            await provisioner.CleanupAsync(workspace, CancellationToken.None);
            throw;
        }
        finally
        {
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, true);
        }
    }

    /// <summary>Diff không được chứa secret và phải có base commit hợp lệ cùng patch không rỗng.</summary>
    private void RequireReviewableDiff(DiffApprovalPayload diff)
    {
        var findings = (
            scanner ?? new RegexSecretScanner(Options.Create(new SecretScanOptions()))
        ).ScanDiff(diff.Patch);
        if (findings.Count > 0)
            throw new SecretDetectedException(findings);
        if (
            !Regex.IsMatch(
                diff.BaseCommit,
                "^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$",
                RegexOptions.CultureInvariant
            ) || string.IsNullOrWhiteSpace(diff.Patch)
        )
            throw new InvalidOperationException(
                "A reviewed base commit and nonempty patch are required."
            );
    }

    /// <summary>Tên nhánh xác định từ project, request và băm của (base commit + patch).</summary>
    private static string BranchFor(WorkRequest request, DiffApprovalPayload diff)
    {
        var digest = Convert
            .ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(diff.BaseCommit + "\n" + diff.Patch))
            )
            .ToLowerInvariant();
        return $"ai/{request.ProjectId:N}/{request.Id:N}-{digest[..12]}";
    }

    /// <summary>
    /// Đo lại thay đổi thật trong workspace; khi sắp commit thì bị từ chối nếu vi phạm,
    /// và nếu cần duyệt thì phải trùng đúng artifact đã được duyệt.
    /// </summary>
    /// <summary>Request, diff đã duyệt và cờ có commit hay không.</summary>
    private sealed record Publication(WorkRequest Request, DiffApprovalPayload Diff, bool Commit);

    private async Task EnforcePolicyAsync(
        Publication publication,
        Hrm.Application.Abstractions.Workspace.Workspace workspace,
        CancellationToken ct
    )
    {
        var (request, diff, commit) = publication;
        var settings = projectPolicies is null
            ? null
            : await projectPolicies.GetEffectiveAsync(request.ProjectId, ct);
        var scope =
            diff.FilesScope
            ?? (
                WorkRequestModes.Normalize(request.Mode) == WorkRequestModes.Analyze
                    ? Array.Empty<string>()
                    : new[] { "**" }
            );
        var report = await changeGuard!.EvaluateAsync(
            workspace.Path,
            workspace.BaseCommit,
            scope,
            settings?.Guardrails,
            ct
        );
        if (commit && report.Verdict.Decision == PolicyDecision.Denied)
            throw new ChangePolicyException(report.Verdict);
        if (commit && report.Verdict.Decision == PolicyDecision.NeedsApproval)
        {
            var approved = approvals is null
                ? null
                : await approvals.GetApprovedDiffAsync(request.Id, ct);
            if (approved is null || !diff.SameArtifact(approved))
                throw new ChangePolicyException(report.Verdict);
        }
    }

    /// <summary>Commit xác định (ngày cố định theo request, không hook, không ký) để dựng lại cùng SHA.</summary>
    private async Task CommitAsync(
        WorkRequest request,
        Hrm.Application.Abstractions.Workspace.Workspace workspace,
        string temporary,
        CancellationToken ct
    )
    {
        var hooks = Path.Combine(temporary, "no-hooks");
        Directory.CreateDirectory(hooks);
        var date = request.CreatedUtc.ToString("O", CultureInfo.InvariantCulture);
        await Git(
            workspace.Path,
            ct,
            new Dictionary<string, string>
            {
                ["GIT_AUTHOR_DATE"] = date,
                ["GIT_COMMITTER_DATE"] = date,
            },
            "-c",
            "core.hooksPath=" + hooks,
            "-c",
            "commit.gpgsign=false",
            "-c",
            "user.name=" + dispatchOptions.Value.GitUserName,
            "-c",
            "user.email=" + dispatchOptions.Value.GitUserEmail,
            "commit",
            "-m",
            $"chore: apply reviewed WorkRequest {request.Id:N}"
        );
    }

    public Task CleanupAsync(
        Hrm.Application.Abstractions.Workspace.Workspace workspace,
        CancellationToken ct
    ) => provisioner.CleanupAsync(workspace, ct);

    private async Task Git(
        string cwd,
        CancellationToken ct,
        IDictionary<string, string>? env,
        params string[] args
    )
    {
        var result = await GitRunner.RunAsync(
            workspaceOptions.Value.GitExecutable,
            cwd,
            args,
            ct,
            workspaceOptions.Value.GitTimeoutSeconds,
            env
        );
        if (!result.Ok)
            throw new WorkspaceException("Cannot reconstruct the reviewed patch for publishing.");
    }
}
