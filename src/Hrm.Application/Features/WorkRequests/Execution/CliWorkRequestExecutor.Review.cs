using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Cost;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.Prompts;
using Hrm.Application.Features.Security;
using Hrm.Application.Observability;
using Hrm.Domain.Tasks;
using Microsoft.Extensions.Logging;

namespace Hrm.Application.Features.WorkRequests.Execution;

/// <summary>Duyệt diff đã được người chấp thuận, review độc lập và giữ lại diff đã duyệt.</summary>
public sealed partial class CliWorkRequestExecutor
{
    /// <summary>Thứ cần reviewer độc lập xem: yêu cầu, workspace, kết quả đã validate, quyết định định tuyến và diff.</summary>
    private sealed record ReviewSubject(
        WorkRequest Request,
        Workspace Workspace,
        RunResult Result,
        RoutingDecision Decision,
        DiffApprovalPayload Diff
    );

    public async Task<string> ResumeApprovedDiffAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        CancellationToken ct
    )
    {
        if (
            _secretScanner is not null
            && _secretScanner.ScanDiff(diff.Patch) is { Count: > 0 } findings
        )
            throw new WorkRequestExecutionException(
                new SecretDetectedException(findings).Message,
                RunFailureKind.SecretDetected
            );
        var settings = _policies is null
            ? null
            : await _policies.GetEffectiveAsync(request.ProjectId, ct);
        settings = Hrm.Application.Features.Schedules.ScheduleExecutionPolicy.Apply(
            request,
            settings
        );
        EnsureProjectServices(request, settings);
        if (_changeGuard is not null)
            await VerifyApprovedArtifactAsync(request, diff, settings, ct);
        if (settings?.RequireIndependentReview == true && !diff.IndependentReviewPassed)
            diff = await ReviewRetainedDiffAsync(request, diff, settings, ct);
        if (settings?.OpenPullRequest == true)
            await _publisher!.PublishAsync(request, diff, settings, ct);
        else if (
            _changeGuard is not null
            && _reviewWorkspaces is not null
            && !string.IsNullOrWhiteSpace(diff.Patch)
        )
            await RetainReviewedDiffAsync(request, diff, ct);
        return diff.Summary;
    }

    /// <summary>Guardrail resume: chỉ chạy lại đúng artifact đã duyệt, và chính sách vẫn cho phép nó.</summary>
    private async Task VerifyApprovedArtifactAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        EffectiveProjectSettings? settings,
        CancellationToken ct
    )
    {
        var approved = _approvals is null
            ? null
            : await _approvals.GetApprovedDiffAsync(request.Id, ct);
        if (approved is null || !diff.SameArtifact(approved))
            throw new WorkRequestExecutionException(
                "PolicyViolation: resume requires the exact approved artifact and scope.",
                RunFailureKind.PolicyViolation
            );
        if (_reviewWorkspaces is null)
            throw new WorkRequestExecutionException(
                "Guardrail resume workspace service is unavailable.",
                RunFailureKind.PolicyViolation
            );
        var staged = await _reviewWorkspaces.PrepareAsync(request, diff, ct, commit: false);
        try
        {
            await EnsureStagedPolicyAllowedAsync(new(request, diff, staged), settings, ct);
        }
        finally
        {
            await _reviewWorkspaces.CleanupAsync(staged, CancellationToken.None);
        }
    }

    /// <summary>Request, diff đã duyệt và workspace dựng lại từ diff đó để kiểm chính sách.</summary>
    private sealed record StagedCheck(
        WorkRequest Request,
        DiffApprovalPayload Diff,
        Workspace Staged
    );

    private async Task EnsureStagedPolicyAllowedAsync(
        StagedCheck check,
        EffectiveProjectSettings? settings,
        CancellationToken ct
    )
    {
        var (request, diff, staged) = check;
        var scope =
            diff.FilesScope
            ?? (
                WorkRequestModes.Normalize(request.Mode) == WorkRequestModes.Analyze
                    ? Array.Empty<string>()
                    : new[] { "**" }
            );
        var checkedPolicy = await _changeGuard!.EvaluateAsync(
            staged.Path,
            staged.BaseCommit,
            scope,
            settings?.Guardrails,
            ct
        );
        if (checkedPolicy.Verdict.Decision != PolicyDecision.Denied)
            return;

        var retainedRun = (await _repo.GetRunsAsync(request.Id, ct))
            .OrderByDescending(r => r.StartedUtc)
            .FirstOrDefault();
        if (retainedRun is not null)
        {
            retainedRun.RecordPolicyViolations(
                _redactor.Redact(JsonSerializer.Serialize(checkedPolicy.Verdict.Violations))
            );
            await _repo.UpdateRunAsync(retainedRun, CancellationToken.None);
        }
        throw new ChangePolicyException(checkedPolicy.Verdict);
    }

    /// <summary>Snapshot đã duyệt cũ chưa qua reviewer độc lập: review mà không chạy lại implementer.</summary>
    private async Task<DiffApprovalPayload> ReviewRetainedDiffAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        EffectiveProjectSettings settings,
        CancellationToken ct
    )
    {
        var run =
            (await _repo.GetRunsAsync(request.Id, ct))
                .Where(r =>
                    r.Status == AgentRunStatus.Completed && !string.IsNullOrWhiteSpace(r.ResultJson)
                )
                .OrderByDescending(r => r.StartedUtc)
                .FirstOrDefault()
            ?? throw new WorkRequestExecutionException(
                "Approved diff has no retained validated result for independent review."
            );
        var result =
            JsonSerializer.Deserialize<RunResult>(
                run.ResultJson!,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }
            ) ?? throw new WorkRequestExecutionException("Approved diff result is invalid.");
        var decision = await RetainedReviewDecisionAsync(request, settings, new(result, run), ct);
        var reviewWorkspace = await _reviewWorkspaces!.PrepareAsync(
            request,
            diff,
            ct,
            commit: false
        );
        try
        {
            await WriteReviewArtifactsAsync(reviewWorkspace, result, diff, ct);
            await ReviewInWorkspaceAsync(
                new ReviewSubject(request, reviewWorkspace, result, decision, diff),
                settings,
                ct
            );
            return diff with { IndependentReviewPassed = true };
        }
        finally
        {
            await _reviewWorkspaces.CleanupAsync(reviewWorkspace, CancellationToken.None);
        }
    }

    /// <summary>Kết quả đã lưu của implementer và run tạo ra nó.</summary>
    private sealed record RetainedRun(RunResult Result, AgentRun Run);

    private async Task<RoutingDecision> RetainedReviewDecisionAsync(
        WorkRequest request,
        EffectiveProjectSettings settings,
        RetainedRun retained,
        CancellationToken ct
    )
    {
        var (result, run) = retained;
        var decision = await _router.RouteAsync(
            new RoutingInput(
                request.Title,
                request.Description,
                result.FilesChanged.Select(f => f.Path).ToArray(),
                Policy: settings.ToRoutingPolicy(),
                CostContext: new RoutingCostContext(request.Id, request.TenantId, request.ProjectId)
            ),
            ct
        );
        if (!Enum.TryParse<ModelTier>(run.Tier, out var floor) || !Enum.IsDefined(floor))
            throw new WorkRequestExecutionException("Retained implementer tier is invalid.");
        while (decision.Tier < floor)
            decision =
                _router.Escalate(decision)
                ?? throw new WorkRequestExecutionException(
                    "Project tier cap prevents required independent review."
                );
        return decision;
    }

    private async Task RetainReviewedDiffAsync(
        WorkRequest request,
        DiffApprovalPayload diff,
        CancellationToken ct
    )
    {
        var retained = await _reviewWorkspaces!.PrepareAsync(request, diff, ct);
        await _reviewWorkspaces.CleanupAsync(retained, CancellationToken.None);
    }

    private async Task ReviewAsync(
        ReviewSubject subject,
        EffectiveProjectSettings settings,
        CancellationToken ct
    )
    {
        var diff = subject.Diff;
        if (string.IsNullOrWhiteSpace(diff.Patch))
        {
            await ReviewInWorkspaceAsync(subject, settings, ct);
            return;
        }
        // Reviewer sees the same immutable patch that will be approved/published, not a different agent tree.
        var workspace = await _reviewWorkspaces!.PrepareAsync(
            subject.Request,
            diff,
            ct,
            commit: false
        );
        try
        {
            await WriteReviewArtifactsAsync(workspace, subject.Result, diff, ct);
            await ReviewInWorkspaceAsync(subject with { Workspace = workspace }, settings, ct);
        }
        finally
        {
            await _reviewWorkspaces.CleanupAsync(workspace, CancellationToken.None);
        }
    }

    private static async Task WriteReviewArtifactsAsync(
        Workspace workspace,
        RunResult result,
        DiffApprovalPayload diff,
        CancellationToken ct
    )
    {
        var artifacts = Path.Combine(workspace.Path, ".ai-run");
        Directory.CreateDirectory(artifacts);
        await File.WriteAllTextAsync(
            Path.Combine(artifacts, "result.json"),
            JsonSerializer.Serialize(
                result,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }
            ),
            ct
        );
        await File.WriteAllTextAsync(Path.Combine(artifacts, "changes.patch"), diff.Patch, ct);
        await File.WriteAllTextAsync(Path.Combine(artifacts, "report.md"), diff.Summary, ct);
        await File.WriteAllTextAsync(
            Path.Combine(artifacts, "verify.log"),
            "Original output contract validated. Independently rerun checks.",
            ct
        );
    }

    private async Task ReviewInWorkspaceAsync(
        ReviewSubject subject,
        EffectiveProjectSettings settings,
        CancellationToken ct
    )
    {
        var review = await RunIndependentReviewAsync(subject, settings, ct);
        if (
            review.Decision != ReviewDecisionKind.Accept
            || review.Findings.Any(f =>
                string.Equals(f.Severity, "blocker", StringComparison.OrdinalIgnoreCase)
                || string.Equals(f.Severity, "major", StringComparison.OrdinalIgnoreCase)
            )
        )
            throw new WorkRequestExecutionException(
                "Required independent reviewer rejected the change."
            );
    }

    private async Task<ReviewDecision> RunIndependentReviewAsync(
        ReviewSubject subject,
        EffectiveProjectSettings settings,
        CancellationToken ct
    )
    {
        var request = subject.Request;
        var workspace = subject.Workspace;
        var decision = subject.Decision;
        var diff = subject.Diff;
        var package = new WorkPackage(
            $"WR-{request.Id:N}",
            request.Id.ToString("N"),
            request.Title,
            "implementer",
            decision.Tier.ToString(),
            decision.Cli,
            Array.Empty<string>(),
            diff.FilesScope ?? subject.Result.FilesChanged.Select(f => f.Path).ToArray(),
            Array.Empty<string>(),
            workspace.BranchName,
            decision.TimeoutMinutes,
            request.Description
        );
        var before = await _git!.SnapshotAsync(workspace.Path, ct);
        try
        {
            return await _reviewer!.ReviewAsync(
                new PackageReviewRequest(
                    package,
                    workspace,
                    subject.Result,
                    decision,
                    diff.BaseCommit,
                    1,
                    request.Id,
                    request.ProjectId,
                    settings.AllowNetwork
                ),
                ct
            );
        }
        catch (ReviewUnavailableException)
        {
            throw new WorkRequestExecutionException(
                "Required independent reviewer did not produce a valid decision."
            );
        }
        finally
        {
            var after = await _git.SnapshotAsync(workspace.Path, CancellationToken.None);
            if (after != before)
            {
                await _git.RestoreAsync(workspace.Path, before, CancellationToken.None);
                throw new WorkRequestExecutionException(
                    "Independent reviewer modified the reviewed workspace; review rejected."
                );
            }
        }
    }
}
