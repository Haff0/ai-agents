using System.Text.Json;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.WorkRequests.Execution;
using Microsoft.Extensions.Logging;
using static Hrm.Application.Features.Dispatch.PackageText;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Application.Features.Dispatch;

/// <summary>Một lượt chạy implementer trong workspace riêng: các bước nối tiếp, bước nào trả <c>PackageAttempt</c> thì dừng.</summary>
public sealed partial class PackageExecutor
{
    private TimeSpan ValidationTimeout =>
        TimeSpan.FromMinutes(_candidatePolicy.ValidationTimeoutMinutes);

    private async Task<PackageAttempt> RunAttemptAsync(
        PackageExecutionRequest request,
        PackageRunState state,
        string branch,
        CancellationToken ct
    )
    {
        AppWorkspace workspace;
        try
        {
            workspace = await ProvisionAsync(request, state, branch, ct).ConfigureAwait(false);
        }
        catch (WorkspaceException ex)
        {
            return new PackageAttempt(
                PackageAttemptKind.Failed,
                Safe($"Workspace provisioning failed: {ex.Message}"),
                RunFailureKind.Workspace
            );
        }

        try
        {
            return await RunInWorkspaceAsync(
                new AttemptContext(request, state, workspace, branch),
                ct
            );
        }
        finally
        {
            await CleanupWorkspaceAsync(workspace, request.Package).ConfigureAwait(false);
        }
    }

    private Task<AppWorkspace> ProvisionAsync(
        PackageExecutionRequest request,
        PackageRunState state,
        string branch,
        CancellationToken ct
    ) =>
        _provisioner.ProvisionAsync(
            new WorkspaceRequest(
                Guid.NewGuid(),
                request.RepoUrl,
                state.FixBaseBranch ?? request.BaseBranch,
                branch,
                request.WorkspaceNamespace,
                OwnerWorkRequestId: request.WorkRequestId
            ),
            ct
        );

    private async Task CleanupWorkspaceAsync(AppWorkspace workspace, WorkPackage package)
    {
        try
        {
            await _provisioner
                .CleanupAsync(workspace, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Dọn workspace của package {Package} thất bại", package.Id);
        }
    }

    private async Task<PackageAttempt> RunInWorkspaceAsync(AttemptContext ctx, CancellationToken ct)
    {
        ctx.State.LineageBaseCommit ??= ctx.Workspace.BaseCommit;
        ctx.BaseCommit = ctx.State.LineageBaseCommit;
        PackageAttempt? stop;

        if ((stop = await CheckReviewBaselineAsync(ctx, ct)) is not null)
            return stop;
        if ((stop = await CheckCandidateBaselineAsync(ctx, ct)) is not null)
            return stop;
        if ((stop = await RunImplementerAsync(ctx, ct)) is not null)
            return stop;
        if ((stop = await EnforceChangePolicyAsync(ctx, ct)) is not null)
            return stop;
        if ((stop = await ValidateOutputAsync(ctx, ct)) is not null)
            return stop;
        if ((stop = await RepairOutputAsync(ctx, ct)) is not null)
            return stop;
        if ((stop = CheckReportedStatus(ctx)) is not null)
            return stop;
        if ((stop = await VerifyReviewHostAsync(ctx, ct)) is not null)
            return stop;
        if ((stop = await VerifyCandidateAsync(ctx, ct)) is not null)
            return stop;
        if ((stop = await ScanSecretsAsync(ctx, ct)) is not null)
            return stop;
        return await AcceptOrReviewAsync(ctx, ct);
    }

    private async Task<PackageAttempt?> CheckReviewBaselineAsync(
        AttemptContext ctx,
        CancellationToken ct
    )
    {
        if (!ctx.Request.RequireHostVerification)
            return null;
        var path = ctx.Workspace.Path;
        var before = await _git.SnapshotAsync(path, ct);
        var baseline = await VerifyHostAsync(ctx.Request, path, ct);
        ctx.ReviewBaseline = baseline;
        if (baseline.EnvironmentFailure || before != await _git.SnapshotAsync(path, ct))
            return new PackageAttempt(
                PackageAttemptKind.Blocked,
                "Review baseline validation environment is unavailable or changed tracked inputs."
            );
        return null;
    }

    private async Task<PackageAttempt?> CheckCandidateBaselineAsync(
        AttemptContext ctx,
        CancellationToken ct
    )
    {
        if (!ctx.State.CandidateMode)
            return null;
        var path = ctx.Workspace.Path;
        var inspection = BaselineInspectionRequest(ctx);
        var protectedBaseline = await _candidateInspector!.InspectAsync(inspection, ct);
        var tests = await _candidateValidator!.VerifyAsync(path, ValidationTimeout, null, ct);
        ctx.Candidate = new CandidateBaseline(inspection, protectedBaseline, tests);
        if (!IsTrustworthyBaseline(protectedBaseline, tests))
            return ctx.AtBranch(
                PackageAttemptKind.Blocked,
                "Best-of-N baseline lacks trustworthy passing build/tests.",
                RunFailureKind.RepairStopped
            );
        var afterBaseline = await _candidateInspector.InspectAsync(inspection, ct);
        if (afterBaseline.ProtectedFingerprint != protectedBaseline.ProtectedFingerprint)
            return ctx.AtBranch(
                PackageAttemptKind.Blocked,
                "Baseline validation changed test/config inputs.",
                RunFailureKind.PolicyViolation
            );
        return null;
    }

    private RepairRequest BaselineInspectionRequest(AttemptContext ctx)
    {
        var package = ctx.Package;
        var tenant = _tenant?.TenantId ?? Hrm.Domain.Tenancy.DefaultIds.TenantId;
        return new RepairRequest(
            ctx.Request.WorkRequestId,
            null,
            tenant,
            Hrm.Domain.Tenancy.DefaultIds.ProjectIdFor(tenant),
            package.PlanId,
            package.Id,
            ctx.Workspace.Path,
            ctx.BaseCommit,
            package.FilesScope,
            package.Title,
            ctx.Decision
        );
    }

    private static bool IsTrustworthyBaseline(
        RepairInspection inspection,
        RepairVerification tests
    ) =>
        inspection.Verdict.Decision == PolicyDecision.Allowed
        && tests.Passed
        && tests.TotalTests is >= 1
        && tests.ExecutedTests is >= 1;

    private async Task<PackageAttempt?> RunImplementerAsync(
        AttemptContext ctx,
        CancellationToken ct
    )
    {
        var cliRequest = await BuildCliRequestAsync(ctx, ct);
        try
        {
            ctx.Cli = await RunCliAsync(ctx, cliRequest, ct).ConfigureAwait(false);
        }
        catch (BudgetExceededException ex)
        {
            return new PackageAttempt(
                PackageAttemptKind.Blocked,
                Safe(ex.Message),
                RunFailureKind.BudgetExceeded
            );
        }
        catch (InvalidOperationException ex)
        {
            return new PackageAttempt(
                PackageAttemptKind.Failed,
                Safe($"AI CLI could not run: {ex.Message}"),
                RunFailureKind.CliUnavailable
            );
        }
        return CliFailure(ctx, ctx.Cli);
    }

    private async Task<AiCliRequest> BuildCliRequestAsync(AttemptContext ctx, CancellationToken ct)
    {
        var package = ctx.Package;
        var state = ctx.State;
        var decision = ctx.Decision;
        var memory = await BuildMemoryBlockAsync(ctx, ct);
        var prompt = PackagePromptRenderer.RenderVersioned(
            _prompts,
            new PackagePromptInput(
                package,
                ctx.Branch,
                ctx.BaseCommit,
                state.Feedback,
                state.IsFixRound,
                memory
            )
        );
        ctx.TimeoutMinutes = EffectiveTimeoutMinutes(package, decision, state.Escalations);
        return _prompts.ApplyProfile(
            "implementer",
            prompt,
            new AiCliRequest(
                decision.Cli,
                decision.Model,
                prompt.Text,
                ctx.Workspace.Path,
                TimeSpan.FromMinutes(Math.Max(1, ctx.TimeoutMinutes)),
                ExecutionHints: new SandboxHint(
                    decision.Tier,
                    SandboxSensitivity.FromRoutingReasons(decision.Reasons),
                    ctx.Request.AllowNetwork
                )
            )
        );
    }

    private async Task<string> BuildMemoryBlockAsync(AttemptContext ctx, CancellationToken ct)
    {
        if (
            _projectContext is null
            || !_prompts.Get("implementer").RequiredVariables.Contains("memory_block")
        )
            return "";
        return await _projectContext.BuildAsync(
            new(
                ctx.Request.WorkRequestId,
                ctx.Workspace.Path,
                ctx.Workspace.BaseCommit,
                ctx.Package.Title + "\n" + ctx.Package.Body,
                AllowDefaultProject: true,
                RepoIdentity: ctx.Request.RepoUrl
            ),
            ct
        );
    }

    // Timeout do Director ghi áp cho tier gốc; sau khi leo tier không được thấp hơn ngân sách thời gian của tier mới.
    private static int EffectiveTimeoutMinutes(
        WorkPackage package,
        RoutingDecision decision,
        int escalations
    ) =>
        package.TimeoutMinutes <= 0 ? decision.TimeoutMinutes
        : escalations == 0 ? package.TimeoutMinutes
        : Math.Max(package.TimeoutMinutes, decision.TimeoutMinutes);

    private Task<AiCliResult> RunCliAsync(
        AttemptContext ctx,
        AiCliRequest cliRequest,
        CancellationToken ct
    ) =>
        _costRunner is null
            ? _runner.RunAsync(cliRequest, ct)
            : _costRunner.RunAsync(
                cliRequest,
                new DispatchCostContext(
                    ctx.Request.WorkRequestId,
                    ctx.Package.PlanId,
                    ctx.Package.Id,
                    ctx.Decision.Tier,
                    ctx.Request.ProjectId
                ),
                ct
            );

    private static PackageAttempt? CliFailure(AttemptContext ctx, AiCliResult cli)
    {
        if (cli.ProviderFailure is { } providerFailure)
            throw new ProviderExecutionException(providerFailure, cli.AgentRunId, "implementer");
        if (cli.TimedOut)
            return new PackageAttempt(
                PackageAttemptKind.Failed,
                Safe(
                    $"AI CLI '{ctx.Decision.Cli}' timed out after {ctx.TimeoutMinutes} minute(s)."
                ),
                RunFailureKind.Timeout
            );
        if (cli.ExitCode != 0)
            return new PackageAttempt(
                PackageAttemptKind.Failed,
                Safe(
                    $"AI CLI '{ctx.Decision.Cli}' exited with code {cli.ExitCode}: {Tail(cli.Stderr)}"
                ),
                RunFailureKind.ExitCode
            );
        return null;
    }

    private async Task<PackageAttempt?> EnforceChangePolicyAsync(
        AttemptContext ctx,
        CancellationToken ct
    )
    {
        if (_changeGuard is null)
            return null;
        var changes = await _changeGuard.EvaluateAsync(
            ctx.Workspace.Path,
            ctx.BaseCommit,
            ctx.Package.FilesScope,
            ctx.Request.ChangePolicy,
            ct
        );
        if (changes.Verdict.Decision == PolicyDecision.Allowed)
            return null;

        ctx.State.PolicyViolations = changes.Verdict.Violations;
        await RecordPolicyViolationAsync(ctx, changes.Verdict.Violations);
        await TryRestoreWorkspaceAsync(ctx);
        return new PackageAttempt(
            changes.Verdict.Decision == PolicyDecision.NeedsApproval
                ? PackageAttemptKind.Blocked
                : PackageAttemptKind.Failed,
            new ChangePolicyException(changes.Verdict).Message,
            RunFailureKind.PolicyViolation
        );
    }

    private async Task RecordPolicyViolationAsync(
        AttemptContext ctx,
        IReadOnlyList<PolicyViolation> violations
    )
    {
        if (_costRunner is not null && ctx.Cli.AgentRunId is { } runId)
            await _costRunner.RecordPolicyViolationAsync(
                ctx.Request.WorkRequestId,
                runId,
                _redactor.Redact(JsonSerializer.Serialize(violations)),
                CancellationToken.None
            );
    }

    private async Task TryRestoreWorkspaceAsync(AttemptContext ctx)
    {
        try
        {
            await _changeGuard!.RestoreAsync(
                ctx.Workspace.Path,
                ctx.BaseCommit,
                CancellationToken.None
            );
        }
        catch
        {
            _logger.LogWarning(
                "Policy-rejected package workspace could not be restored; cleanup follows."
            );
        }
    }

    private async Task<PackageAttempt?> ValidateOutputAsync(
        AttemptContext ctx,
        CancellationToken ct
    )
    {
        var report = await ValidateReportAsync(ctx, ct);
        if (!report.Passed || report.Result is null)
        {
            var reasons = string.Join(
                "; ",
                report.Failures.Take(5).Select(f => $"{f.Code}: {f.Message}")
            );
            return new PackageAttempt(
                PackageAttemptKind.Failed,
                Safe($"Output contract validation failed: {reasons}"),
                RunFailureKind.ContractViolation
            );
        }
        ctx.Report = report;
        return null;
    }

    private async Task<ValidationReport> ValidateReportAsync(
        AttemptContext ctx,
        CancellationToken ct
    )
    {
        var report = await _validator
            .ValidateAsync(
                new RunValidationInput(
                    ctx.Workspace.Path,
                    ctx.BaseCommit,
                    ctx.Package.FilesScope,
                    ctx.Package.Id,
                    EnforceScope: _changeGuard is null
                ),
                ct
            )
            .ConfigureAwait(false);
        await RunDiagnosticsCapture.ValidationAsync(_artifacts, ctx.Cli.Capture(), report, ct);
        return report;
    }

    private async Task<PackageAttempt?> RepairOutputAsync(AttemptContext ctx, CancellationToken ct)
    {
        if (!ShouldRepair(ctx))
            return null;
        var state = ctx.State;
        var repaired = await _repair!.RunAsync(BuildRepairRequest(ctx), ct);
        if (repaired.Decision is { } actual)
        {
            if (actual.Tier > state.Decision.Tier)
                state.Escalations++;
            state.Decision = actual;
        }
        if (!repaired.Passed)
            return new PackageAttempt(
                PackageAttemptKind.Failed,
                "Self-repair stopped: " + repaired.Outcome,
                RunFailureKind.RepairStopped
            );

        var report = await ValidateReportAsync(ctx, ct);
        if (!report.Passed || report.Result is null)
            return new PackageAttempt(
                PackageAttemptKind.Failed,
                "Repaired output failed final contract verification.",
                RunFailureKind.RepairStopped
            );
        ctx.Report = report;
        return null;
    }

    private bool ShouldRepair(AttemptContext ctx) =>
        _repair?.Enabled == true
        && ctx.Request.HostVerificationCommands is null
        && !PackageRoles.IsReadOnly(ctx.Package.Role)
        && ctx.Result.Status != "blocked";

    private RepairRequest BuildRepairRequest(AttemptContext ctx)
    {
        var request = ctx.Request;
        var package = ctx.Package;
        var state = ctx.State;
        var tenantId = _tenant?.TenantId ?? Hrm.Domain.Tenancy.DefaultIds.TenantId;
        return new RepairRequest(
            request.WorkRequestId,
            ctx.Cli.AgentRunId,
            tenantId,
            request.ProjectId ?? Hrm.Domain.Tenancy.DefaultIds.ProjectIdFor(tenantId),
            package.PlanId,
            package.Id,
            ctx.Workspace.Path,
            ctx.BaseCommit,
            package.FilesScope,
            package.Title + "\n" + package.Body,
            ctx.Decision,
            ProjectPolicy: request.ChangePolicy,
            AllowNetwork: request.AllowNetwork,
            AdmitInvocation: () => AdmitRepairInvocation(request, state),
            MaxAttempts: _options.EffectiveMaxRunsPerPackage - state.Runs,
            AllowEscalation: state.Escalations < _options.EffectiveMaxEscalations
        );
    }

    private bool AdmitRepairInvocation(PackageExecutionRequest request, PackageRunState state)
    {
        if (
            state.Runs >= _options.EffectiveMaxRunsPerPackage
            || request.Budget is { } budget && !budget.TryConsume()
        )
            return false;
        state.Runs++;
        return true;
    }

    private PackageAttempt? CheckReportedStatus(AttemptContext ctx)
    {
        var result = ctx.Result;
        if (string.Equals(result.Status, "completed", StringComparison.Ordinal))
            return null;

        var detail =
            result.Blockers.Count > 0 ? string.Join("; ", result.Blockers) : result.Summary;
        var reason = Safe($"AI reported status '{result.Status}': {detail}");
        if (string.Equals(result.Status, "blocked", StringComparison.Ordinal))
            return ctx.AtBranch(
                PackageAttemptKind.Blocked,
                reason,
                RunFailureKind.ReportedBlocked,
                result
            );
        return ctx.AtBranch(
            PackageAttemptKind.Failed,
            reason,
            _repair?.Enabled == true ? RunFailureKind.RepairStopped : RunFailureKind.ReportedFailed,
            result
        );
    }

    private async Task<PackageAttempt?> VerifyReviewHostAsync(
        AttemptContext ctx,
        CancellationToken ct
    )
    {
        var request = ctx.Request;
        if (!request.RequireHostVerification)
            return null;
        var path = ctx.Workspace.Path;
        var before = await _git.SnapshotAsync(path, ct);
        var verified = await VerifyHostAsync(request, path, ct);
        var measured = await _changeGuard!.EvaluateAsync(
            path,
            ctx.BaseCommit,
            ctx.Package.FilesScope,
            request.ChangePolicy,
            ct
        );
        var failed =
            !verified.Passed
            || LacksTestEvidence(request, verified)
            || RegressedTestCounts(ctx.ReviewBaseline, verified)
            || before != await _git.SnapshotAsync(path, ct)
            || measured.Verdict.Decision != PolicyDecision.Allowed;
        return failed
            ? new PackageAttempt(
                PackageAttemptKind.Failed,
                "Review failed host build/tests, test-count or change-policy verification.",
                RunFailureKind.RepairStopped
            )
            : null;
    }

    private static bool LacksTestEvidence(
        PackageExecutionRequest request,
        RepairVerification verified
    ) =>
        request.HostVerificationCommands is null
        && (verified.TotalTests is null or < 1 || verified.ExecutedTests is null or < 1);

    private static bool RegressedTestCounts(
        RepairVerification? baseline,
        RepairVerification verified
    ) =>
        baseline?.TotalTests is { } total && verified.TotalTests < total
        || baseline?.ExecutedTests is { } executed && verified.ExecutedTests < executed;

    private async Task<PackageAttempt?> VerifyCandidateAsync(
        AttemptContext ctx,
        CancellationToken ct
    )
    {
        if (!ctx.State.CandidateMode)
            return null;
        var path = ctx.Workspace.Path;
        var baseline = ctx.Candidate!;
        var verified = await _candidateValidator!.VerifyAsync(path, ValidationTimeout, null, ct);
        var lintErrors = await CountLintErrorsAsync(path, ct);
        var inspected = await _candidateInspector!.InspectAsync(baseline.Inspection, ct);
        ctx.State.CandidateScore = ScoreCandidate(baseline, verified, inspected, lintErrors);
        if (!CandidateAccepted(verified, baseline.Tests, PolicyViolated(baseline, inspected)))
            return ctx.AtBranch(
                PackageAttemptKind.Failed,
                "Candidate failed independent build/tests, test counts or frozen test/config guard.",
                RunFailureKind.PolicyViolation,
                ctx.Result
            );
        return null;
    }

    private static bool PolicyViolated(CandidateBaseline baseline, RepairInspection inspected) =>
        inspected.Verdict.Decision != PolicyDecision.Allowed
        || inspected.ProtectedFingerprint != baseline.Protected.ProtectedFingerprint;

    private static CandidateScore ScoreCandidate(
        CandidateBaseline baseline,
        RepairVerification verified,
        RepairInspection inspected,
        int lintErrors
    ) =>
        new(
            verified.Passed,
            false,
            PolicyViolated(baseline, inspected),
            baseline.Tests.TotalTests!.Value,
            verified.TotalTests ?? 0,
            baseline.Tests.ExecutedTests!.Value,
            verified.ExecutedTests ?? 0,
            lintErrors,
            CountChangedLines(inspected.Patch),
            null
        );

    private async Task<int> CountLintErrorsAsync(string path, CancellationToken ct)
    {
        var lintErrors = 0;
        foreach (var command in _candidatePolicy.EffectiveLintCommands)
        {
            var lint = await _candidateLint!.VerifyAsync(
                path,
                new[] { command },
                ValidationTimeout,
                ct
            );
            if (!lint.Passed)
                lintErrors++;
        }
        return lintErrors;
    }

    private static int CountChangedLines(string patch) =>
        patch
            .Split('\n')
            .Count(l =>
                (l.StartsWith('+') && !l.StartsWith("+++"))
                || (l.StartsWith('-') && !l.StartsWith("---"))
            );

    private static bool CandidateAccepted(
        RepairVerification verified,
        RepairVerification baseline,
        bool policyViolation
    ) =>
        verified.Passed
        && !policyViolation
        && !(verified.TotalTests < baseline.TotalTests)
        && !(verified.ExecutedTests < baseline.ExecutedTests)
        && verified.TotalTests is not null
        && verified.ExecutedTests is not null;

    private async Task<PackageAttempt?> ScanSecretsAsync(AttemptContext ctx, CancellationToken ct)
    {
        if (_secretGuard is null)
            return null;
        var findings = await _secretGuard.ScanAsync(ctx.Workspace.Path, ctx.BaseCommit, ct);
        if (findings.Count == 0)
            return null;
        return ctx.AtBranch(
            _secretOptions.Action == SecretScanAction.RequireApproval
                ? PackageAttemptKind.Blocked
                : PackageAttemptKind.Failed,
            new SecretDetectedException(findings).Message,
            RunFailureKind.SecretDetected,
            ctx.Result
        );
    }

    private async Task<PackageAttempt> AcceptOrReviewAsync(AttemptContext ctx, CancellationToken ct)
    {
        var package = ctx.Package;
        // Hợp nhất chỉ mang theo commit: mọi thay đổi còn dang dở (đã qua validate scope) phải thành commit trước khi review.
        await _git.CommitPendingAsync(
                ctx.Workspace.Path,
                $"chore({package.PlanId}): commit pending changes of {package.Id}",
                ct
            )
            .ConfigureAwait(false);

        var accepted = NeedsReview(ctx)
            ? await ReviewAsync(ctx, ct).ConfigureAwait(false)
            : ctx.AtBranch(PackageAttemptKind.Accepted, null, RunFailureKind.Other, ctx.Result);
        if (accepted.Kind == PackageAttemptKind.Accepted)
            await SuggestRecoveredMemoryAsync(ctx, ct);
        if (ctx.State.CandidateScore is { } score)
            ctx.State.CandidateScore = score with
            {
                ReviewAccepted = accepted.Kind == PackageAttemptKind.Accepted,
            };
        return accepted;
    }

    private static bool NeedsReview(AttemptContext ctx) =>
        ctx.Request.RequireHostVerification || PackageRoles.RequiresReview(ctx.Package.Role);

    private Task<PackageAttempt> ReviewAsync(AttemptContext ctx, CancellationToken ct) =>
        _reviewGate.ReviewAsync(
            ctx.Request,
            ctx.State,
            new ReviewTarget(ctx.Workspace, ctx.Result, ctx.BaseCommit, ctx.Branch),
            ct
        );

    private async Task SuggestRecoveredMemoryAsync(AttemptContext ctx, CancellationToken ct)
    {
        if (_memorySuggestions != null && ctx.Cli.AgentRunId is { } parentRun)
            await _memorySuggestions.SuggestRecoveredAsync(
                ctx.Request.WorkRequestId,
                parentRun,
                ctx.BaseCommit,
                ct
            );
    }

    private async Task<RepairVerification> VerifyHostAsync(
        PackageExecutionRequest request,
        string path,
        CancellationToken ct
    )
    {
        if (request.HostVerificationCommands is null)
            return await _candidateValidator!.VerifyAsync(
                path,
                ValidationTimeout,
                request.AllowNetwork,
                ct
            );
        Hrm.Application.Abstractions.MultiRepo.RepoVerificationContext.ValidateCommands(
            request.HostVerificationCommands
        );
        if (_candidateLint is null)
            return new(false, "Repository verifier unavailable", EnvironmentFailure: true);
        using var verification =
            Hrm.Application.Abstractions.MultiRepo.RepoVerificationContext.Enter(
                new(request.AllowNetwork == true, [])
            );
        var result = await _candidateLint.VerifyAsync(
            path,
            request.HostVerificationCommands,
            ValidationTimeout,
            ct
        );
        return new(result.Passed, result.LogTail ?? "Repository verification finished.");
    }

    /// <summary>Dữ liệu dùng chung giữa các bước của một lượt chạy trong workspace.</summary>
    private sealed class AttemptContext(
        PackageExecutionRequest request,
        PackageRunState state,
        AppWorkspace workspace,
        string branch
    )
    {
        public PackageExecutionRequest Request { get; } = request;
        public WorkPackage Package { get; } = request.Package;
        public PackageRunState State { get; } = state;
        public AppWorkspace Workspace { get; } = workspace;
        public string Branch { get; } = branch;

        /// <summary>Quyết định định tuyến tại lúc bắt đầu lượt chạy; <c>State.Decision</c> có thể đổi khi sửa/leo tier.</summary>
        public RoutingDecision Decision { get; } = state.Decision;

        public string BaseCommit { get; set; } = "";
        public RepairVerification? ReviewBaseline { get; set; }
        public CandidateBaseline? Candidate { get; set; }
        public AiCliResult Cli { get; set; } = null!;
        public int TimeoutMinutes { get; set; }
        public ValidationReport Report { get; set; } = null!;

        public RunResult Result => Report.Result!;

        public PackageAttempt AtBranch(
            PackageAttemptKind kind,
            string? reason,
            RunFailureKind failureKind,
            RunResult? result = null
        ) => new(kind, reason, failureKind, result, Branch, Workspace.RepoPath);
    }

    private sealed record CandidateBaseline(
        RepairRequest Inspection,
        RepairInspection Protected,
        RepairVerification Tests
    );
}
