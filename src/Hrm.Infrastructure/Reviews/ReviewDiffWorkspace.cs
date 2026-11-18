using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Infrastructure.Reviews;

/// <summary>Extract only the independently accepted diff; reconstruct one deterministic host commit on the pinned PR head.</summary>
public sealed class ReviewDiffWorkspace(
    IWorkspaceProvisioner provisioner,
    IOptions<WorkspaceOptions> options,
    IOptions<DispatchOptions> dispatch,
    IWorkspaceChangeGuard guard,
    ISecretScanner scanner,
    IOutputRedactor redactor,
    IProjectPolicyProvider policies
)
{
    public async Task<string> CurrentDiffAsync(
        WorkRequest parent,
        ReviewRound round,
        CancellationToken ct
    )
    {
        var workspace = await Provision(parent, round.HeadSha, ct);
        try
        {
            if (workspace.BaseCommit != round.HeadSha)
                throw new InvalidOperationException("Review head mismatch.");
            // Never interpret a reviewer-provided ref or execute commands supplied by a comment.
            var diff = await Git(
                workspace.Path,
                ct,
                "diff",
                "--no-ext-diff",
                "--no-color",
                "--unified=3",
                "refs/remotes/origin/" + round.BaseBranch + "..." + round.HeadSha,
                "--"
            );
            var safe = redactor.Redact(diff);
            return safe[..Math.Min(safe.Length, 16000)];
        }
        finally
        {
            await provisioner.CleanupAsync(workspace, CancellationToken.None);
        }
    }

    public async Task<DiffApprovalPayload> ExtractAsync(
        WorkRequest parent,
        ReviewRound round,
        PackageOutcome outcome,
        CancellationToken ct
    )
    {
        if (
            !outcome.IsAccepted
            || outcome.Branch is null
            || outcome.Result is null
            || outcome.ReviewRounds < 1
        )
            throw new InvalidOperationException("Review fix lacks independent acceptance.");
        var workspace = await Provision(parent, outcome.Branch, ct);
        try
        {
            await Git(workspace.Path, ct, "merge-base", "--is-ancestor", round.HeadSha, "HEAD");
            var settings = await policies.GetEffectiveAsync(parent.ProjectId, ct);
            var measured = await guard.EvaluateAsync(
                workspace.Path,
                round.HeadSha,
                new[] { "**" },
                settings.Guardrails,
                ct
            );
            ValidatePatch(measured);
            return new(
                round.HeadSha,
                measured.Patch,
                "Validated review fix for round " + round.Index
            )
            {
                IndependentReviewPassed = true,
                FilesScope = new[] { "**" },
            };
        }
        finally
        {
            await provisioner.CleanupAsync(workspace, CancellationToken.None);
        }
    }

    /// <summary>Request cha, vòng review và payload đã duyệt dùng để dựng lại commit.</summary>
    private sealed record PublishContext(
        WorkRequest Parent,
        ReviewRound Round,
        DiffApprovalPayload Payload
    );

    public async Task<AppWorkspace> PrepareAsync(
        WorkRequest parent,
        ReviewRound round,
        CancellationToken ct
    )
    {
        var payload = ReadApprovedPayload(round);
        var workspace = await Provision(parent, round.HeadSha, ct);
        var temporary = Path.Combine(
            Path.GetTempPath(),
            "hrm-review-" + Guid.NewGuid().ToString("N")
        );
        try
        {
            if (workspace.BaseCommit != round.HeadSha)
                throw new InvalidOperationException("Review publish head mismatch.");
            Directory.CreateDirectory(temporary);
            await ApplyApprovedPatchAsync(new(parent, round, payload), workspace, temporary, ct);
            await CommitAsync(workspace, round, temporary, ct);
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

    /// <summary>Snapshot phải khớp hash, đúng base commit và đã qua review độc lập.</summary>
    private static DiffApprovalPayload ReadApprovedPayload(ReviewRound round)
    {
        if (
            round.Snapshot is null
            || round.SnapshotHash
                != Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(round.Snapshot)))
        )
            throw new InvalidOperationException("Review snapshot hash mismatch.");
        var payload =
            JsonSerializer.Deserialize<DiffApprovalPayload>(round.Snapshot)
            ?? throw new InvalidOperationException("Review snapshot is missing.");
        if (payload.BaseCommit != round.HeadSha || !payload.IndependentReviewPassed)
            throw new InvalidOperationException("Review artifact base/acceptance mismatch.");
        return payload;
    }

    /// <summary>Áp patch đã duyệt lên workspace và đo lại: kết quả phải đúng chính sách và trùng patch đã duyệt.</summary>
    private async Task ApplyApprovedPatchAsync(
        PublishContext context,
        AppWorkspace workspace,
        string temporary,
        CancellationToken ct
    )
    {
        var (parent, round, payload) = context;
        var patch = Path.Combine(temporary, "approved.patch");
        await File.WriteAllTextAsync(patch, payload.Patch, ct);
        await Git(workspace.Path, ct, "apply", "--index", "--whitespace=nowarn", "--", patch);
        var settings = await policies.GetEffectiveAsync(parent.ProjectId, ct);
        var actual = await guard.EvaluateAsync(
            workspace.Path,
            round.HeadSha,
            payload.FilesScope ?? new[] { "**" },
            settings.Guardrails,
            ct
        );
        ValidatePatch(actual);
        if (actual.Patch != payload.Patch)
            throw new InvalidOperationException("Reconstructed review patch changed.");
    }

    /// <summary>Commit xác định (ngày cố định, không hook, không ký) để dựng lại cùng một SHA ở mọi lần thử.</summary>
    private async Task CommitAsync(
        AppWorkspace workspace,
        ReviewRound round,
        string temporary,
        CancellationToken ct
    )
    {
        var hooks = Path.Combine(temporary, "no-hooks");
        Directory.CreateDirectory(hooks);
        var date = round.CreatedUtc.ToString("O", CultureInfo.InvariantCulture);
        var result = await GitRunner.RunAsync(
            options.Value.GitExecutable,
            workspace.Path,
            new[]
            {
                "-c",
                "core.hooksPath=" + hooks,
                "-c",
                "commit.gpgsign=false",
                "-c",
                "user.name=" + dispatch.Value.GitUserName,
                "-c",
                "user.email=" + dispatch.Value.GitUserEmail,
                "commit",
                "-m",
                $"fix(review): address feedback round {round.Index} ({round.Id:N})",
            },
            ct,
            options.Value.GitTimeoutSeconds,
            new Dictionary<string, string>
            {
                ["GIT_AUTHOR_DATE"] = date,
                ["GIT_COMMITTER_DATE"] = date,
            },
            maxOutputChars: 8192
        );
        if (!result.Ok)
            throw new InvalidOperationException("Review host commit failed.");
    }

    public Task CleanupAsync(AppWorkspace workspace) =>
        provisioner.CleanupAsync(workspace, CancellationToken.None);

    public async Task<string> HeadAsync(AppWorkspace workspace, CancellationToken ct) =>
        (await Git(workspace.Path, ct, "rev-parse", "HEAD")).Trim();

    private void ValidatePatch(WorkspacePolicyReport actual)
    {
        if (actual.Verdict.Decision != PolicyDecision.Allowed)
            throw new ChangePolicyException(actual.Verdict);
        if (
            string.IsNullOrWhiteSpace(actual.Patch)
            || actual.Patch.Length > 1_000_000
            || scanner.ScanDiff(actual.Patch).Count > 0
            || redactor.Redact(actual.Patch) != actual.Patch
        )
            throw new InvalidOperationException(
                "Review diff is empty, too large or contains sensitive data."
            );
    }

    private Task<AppWorkspace> Provision(WorkRequest parent, string @base, CancellationToken ct) =>
        provisioner.ProvisionAsync(
            new(
                Guid.NewGuid(),
                parent.RepoUrl,
                @base,
                "ai/review-local/" + Guid.NewGuid().ToString("N"),
                TenantNamespaces.WorkspaceSegment(parent.TenantId, parent.ProjectId),
                parent.Id
            ),
            ct
        );

    private async Task<string> Git(string path, CancellationToken ct, params string[] args)
    {
        var result = await GitRunner.RunAsync(
            options.Value.GitExecutable,
            path,
            args,
            ct,
            options.Value.GitTimeoutSeconds,
            maxOutputChars: 2_000_000
        );
        if (!result.Ok || result.OutputTruncated)
            throw new InvalidOperationException("Review Git operation failed or exceeded limits.");
        return result.StdOut;
    }
}
