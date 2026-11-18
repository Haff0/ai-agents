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

/// <summary>Một lượt chạy trong workspace riêng: các bước nối tiếp, bước nào thất bại thì ném <see cref="WorkRequestExecutionException"/>.</summary>
public sealed partial class CliWorkRequestExecutor
{
    /// <summary>Dữ liệu dùng chung giữa các bước của một lượt chạy.</summary>
    private sealed class RunContext(
        Attempt attempt,
        Workspace workspace,
        string branch,
        RunState state
    )
    {
        public Attempt A { get; } = attempt;
        public WorkRequest Request { get; } = attempt.Request;
        public Workspace Workspace { get; } = workspace;
        public string Branch { get; } = branch;
        public RunState State { get; } = state;
        public AgentRun Run { get; } = state.Run;

        /// <summary>Quyết định định tuyến hiện hành; vòng sửa có thể đổi tier.</summary>
        public RoutingDecision Decision { get; set; } = attempt.Decision;

        public AiCliRequest CliRequest { get; set; } = null!;
        public AiCliResult Cli { get; set; } = null!;
        public WorkspacePolicyReport? Changes { get; set; }
        public ValidationReport Report { get; set; } = null!;
        public string? ResultJson { get; set; }
        public string Patch { get; set; } = string.Empty;
        public DiffApprovalPayload Diff { get; set; } = null!;
        public string ValidatedSummary { get; set; } = string.Empty;

        public RunResult Result => Report.Result!;
    }

    private async Task<string> RunAttemptCoreAsync(
        Attempt a,
        BudgetReservation? reservation,
        CancellationToken ct
    )
    {
        var request = a.Request;
        var attempt = (await _repo.GetRunsAsync(request.Id, ct)).Count + 1;
        var branch = TenantNamespaces.BranchName(
            request.ProjectId,
            request.TenantId,
            request.Id,
            attempt
        );
        var workspace = await ProvisionWorkspaceAsync(request, branch, ct);
        var ctx = new RunContext(a, workspace, branch, await StartRunAsync(a, reservation));

        try
        {
            return await ExecuteRunAsync(ctx, ct);
        }
        catch (OperationCanceledException)
        {
            await RecordCancelledAsync(ctx);
            throw;
        }
        catch (Exception ex) when (ctx.Run.Status == AgentRunStatus.Running)
        {
            await RecordUnexpectedFailureAsync(ctx, ex);
            throw;
        }
        finally
        {
            try
            {
                await _provisioner.CleanupAsync(workspace, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Workspace cleanup failed for WorkRequest {Id}", request.Id);
            }
        }
    }

    private async Task<Workspace> ProvisionWorkspaceAsync(
        WorkRequest request,
        string branch,
        CancellationToken ct
    )
    {
        try
        {
            return await _provisioner.ProvisionAsync(
                new WorkspaceRequest(
                    request.Id,
                    request.RepoUrl,
                    string.IsNullOrWhiteSpace(request.Branch) ? DefaultBaseBranch : request.Branch!,
                    branch,
                    TenantNamespaces.WorkspaceSegment(request.TenantId, request.ProjectId)
                ),
                ct
            );
        }
        catch (WorkspaceException ex)
        {
            throw new WorkRequestExecutionException(
                Safe($"Workspace provisioning failed: {ex.Message}"),
                RunFailureKind.Workspace
            );
        }
    }

    private async Task<RunState> StartRunAsync(Attempt a, BudgetReservation? reservation)
    {
        var decision = a.Decision;
        var request = a.Request;
        var run = AgentRun.Start(
            request.Id,
            decision.Cli,
            decision.Model,
            decision.Tier.ToString(),
            a.PackageId,
            decision.Source.ToString(),
            tenantId: request.TenantId,
            triggerSource: RunTriggerSourceContext.Resolve(request.Id, request.TenantId)
        );
        var selectedTemplate = _prompts.Get("executor");
        run.RecordPromptTemplate(selectedTemplate.Id, selectedTemplate.Version);
        await _repo.AddRunAsync(run, CancellationToken.None);
        return new RunState(run, await BeginRoutingLogAsync(a, run)) { Reservation = reservation };
    }

    private async Task RecordCancelledAsync(RunContext ctx)
    {
        var run = ctx.Run;
        if (run.Status != AgentRunStatus.Running)
            return;
        await PreserveRepairSummaryAsync(ctx.State, ctx.Request.Id);
        await CaptureCostAsync(ctx.State, RunStatusLabels.Cancelled);
        run.Fail("Cancelled");
        await _repo.UpdateRunAsync(run, CancellationToken.None);
        await CompleteRoutingLogAsync(ctx.State, RoutingOutcome.Cancelled, "Cancelled");
    }

    private async Task RecordUnexpectedFailureAsync(RunContext ctx, Exception ex)
    {
        await PreserveRepairSummaryAsync(ctx.State, ctx.Request.Id);
        await CaptureCostAsync(ctx.State, RunStatusLabels.Failed);
        ctx.Run.Fail(Safe($"Unexpected error: {ex.Message}"));
        await _repo.UpdateRunAsync(ctx.Run, CancellationToken.None);
        await CompleteRoutingLogAsync(ctx.State, RoutingOutcome.Failed, "Unexpected");
    }

    private async Task<string> ExecuteRunAsync(RunContext ctx, CancellationToken ct)
    {
        await RunCliAsync(ctx, ct);
        await EnforceChangePolicyAsync(ctx, ct);
        await ValidateOutputAsync(ctx, ct);
        await RepairOutputAsync(ctx, ct);
        await EnsureCompletedAsync(ctx);
        await ReadPatchAsync(ctx, ct);
        await ScanSecretsAsync(ctx, ct);
        await PrepareDiffAndReviewAsync(ctx, ct);
        await CompleteRunAsync(ctx, ct);
        await RequestDiffApprovalIfNeededAsync(ctx, ct);
        return await PublishAsync(ctx, ct);
    }

    // ---- CLI ----

    private async Task RunCliAsync(RunContext ctx, CancellationToken ct)
    {
        var state = ctx.State;
        var decision = ctx.Decision;
        var cliRequest = await BuildCliRequestAsync(ctx, ct);
        state.CliRequest = cliRequest;
        ctx.CliRequest = cliRequest;

        AiCliResult cli;
        try
        {
            using var activity = HrmTelemetry.Activities.StartActivity(
                "hrm.cli.run",
                ActivityKind.Internal
            );
            activity?.SetTag("hrm.cli", decision.Cli);
            activity?.SetTag("hrm.tier", decision.Tier.ToString());
            state.CliInvoked = _runner is not IProviderAwareAiCliRunner;
            cli = await _runner.RunAsync(
                cliRequest with
                {
                    InvocationStarting = () => state.CliInvoked = true,
                },
                ct
            );
            activity?.SetStatus(
                cli.ExitCode == 0 && !cli.TimedOut
                    ? ActivityStatusCode.Ok
                    : ActivityStatusCode.Error
            );
            state.Cli = cli;
            state.CliInvoked = cli.InvocationStarted;
        }
        catch (InvalidOperationException ex)
        {
            state.CliInvoked = false;
            throw await FailAsync(
                state,
                RunFailureKind.CliUnavailable,
                $"AI CLI could not run: {ex.Message}",
                null
            );
        }

        ctx.Cli = cli;
        await CheckCliResultAsync(ctx);
    }

    private async Task<AiCliRequest> BuildCliRequestAsync(RunContext ctx, CancellationToken ct)
    {
        var a = ctx.A;
        var request = ctx.Request;
        var decision = ctx.Decision;
        var workspace = ctx.Workspace;
        var related = await BuildCodeContextAsync(a, workspace, ct);
        var memory = await BuildMemoryBlockAsync(ctx, ct);
        var prompt = RunPromptRenderer.RenderVersioned(
            _prompts,
            a.PackageId,
            request.Title,
            request.Description,
            a.Plan,
            a.Mode,
            ctx.Branch,
            a.PreviousFailure,
            related,
            memory
        );
        var cliRequest = _prompts.ApplyProfile(
            "executor",
            prompt,
            new AiCliRequest(
                decision.Cli,
                decision.Model,
                prompt.Text,
                workspace.Path,
                TimeSpan.FromMinutes(Math.Max(1, decision.TimeoutMinutes)),
                ExecutionHints: new SandboxHint(
                    decision.Tier,
                    SandboxSensitivity.FromRoutingReasons(decision.Reasons),
                    a.Settings?.AllowNetwork
                )
            )
        );
        return cliRequest with
        {
            CaptureContext = new RunCaptureContext(
                request.TenantId,
                request.ProjectId,
                request.Id,
                ctx.Run.Id
            ),
        };
    }

    private async Task<string> BuildMemoryBlockAsync(RunContext ctx, CancellationToken ct)
    {
        if (
            _projectContext is null
            || !_prompts.Get("executor").RequiredVariables.Contains("memory_block")
        )
            return "";
        return await _projectContext.BuildAsync(
            new(
                ctx.Request.Id,
                ctx.Workspace.Path,
                ctx.Workspace.BaseCommit,
                ctx.Request.Title + "\n" + ctx.Request.Description
            ),
            ct
        );
    }

    private async Task CheckCliResultAsync(RunContext ctx)
    {
        var cli = ctx.Cli;
        var decision = ctx.Decision;
        if (cli.ProviderFailure is { } providerFailure)
        {
            ctx.Run.RecordProviderFailure(
                providerFailure.Kind.ToString(),
                providerFailure.RetryAfterUtc
            );
            await FailAsync(
                ctx.State,
                RunFailureKind.ProviderFailure,
                providerFailure.Message,
                null
            );
            throw new ProviderExecutionException(providerFailure, ctx.Run.Id);
        }
        if (cli.TimedOut)
            throw await FailAsync(
                ctx.State,
                RunFailureKind.Timeout,
                $"AI CLI '{decision.Cli}' timed out after {decision.TimeoutMinutes} minute(s).",
                null
            );
        if (cli.ExitCode != 0)
            throw await FailAsync(
                ctx.State,
                RunFailureKind.ExitCode,
                $"AI CLI '{decision.Cli}' exited with code {cli.ExitCode}: {Tail(cli.Stderr)}",
                null
            );
    }

    // ---- change policy, validation, repair ----

    private async Task EnforceChangePolicyAsync(RunContext ctx, CancellationToken ct)
    {
        var changes = await EvaluateChangesAsync(ctx, ct);
        ctx.Changes = changes;
        if (changes?.Verdict.Violations.Count > 0)
            ctx.Run.RecordPolicyViolations(
                _redactor.Redact(JsonSerializer.Serialize(changes.Verdict.Violations))
            );
        if (
            changes?.Verdict.Decision == PolicyDecision.Denied
            || changes?.Verdict.Decision == PolicyDecision.NeedsApproval && _approvals is null
        )
        {
            var error = await FailAsync(
                ctx.State,
                RunFailureKind.PolicyViolation,
                new ChangePolicyException(changes.Verdict).Message,
                null
            );
            await TryRestoreWorkspaceAsync(ctx);
            throw error;
        }
    }

    private async Task<WorkspacePolicyReport?> EvaluateChangesAsync(
        RunContext ctx,
        CancellationToken ct
    ) =>
        _changeGuard is null
            ? null
            : await _changeGuard.EvaluateAsync(
                ctx.Workspace.Path,
                ctx.Workspace.BaseCommit,
                ctx.A.FilesScope,
                ctx.A.Settings?.Guardrails,
                ct
            );

    private async Task TryRestoreWorkspaceAsync(RunContext ctx)
    {
        try
        {
            await _changeGuard!.RestoreAsync(
                ctx.Workspace.Path,
                ctx.Workspace.BaseCommit,
                CancellationToken.None
            );
        }
        catch
        {
            _logger.LogWarning(
                "Policy-rejected workspace could not be restored; cleanup will remove it."
            );
        }
    }

    private async Task ValidateOutputAsync(RunContext ctx, CancellationToken ct)
    {
        var report = await ValidateWorkspaceAsync(ctx, ct);
        ctx.Report = report;
        ctx.ResultJson = await ReadResultJsonAsync(ctx.Workspace.Path, ct);
        ctx.State.AgentUsage = report.Result?.Usage;

        if (report.Passed)
            return;
        var reasons = string.Join(
            "; ",
            report.Failures.Take(5).Select(f => $"{f.Code}: {f.Message}")
        );
        throw await FailAsync(
            ctx.State,
            RunFailureKind.ContractViolation,
            $"Output contract validation failed: {reasons}",
            ctx.ResultJson
        );
    }

    private async Task<ValidationReport> ValidateWorkspaceAsync(
        RunContext ctx,
        CancellationToken ct
    )
    {
        var report = await _validator.ValidateAsync(
            new RunValidationInput(
                ctx.Workspace.Path,
                ctx.Workspace.BaseCommit,
                ctx.A.FilesScope,
                ctx.A.PackageId,
                EnforceScope: _changeGuard is null
            ),
            ct
        );
        await RunDiagnosticsCapture.ValidationAsync(
            _artifacts,
            ctx.Cli.Capture() ?? ctx.CliRequest.Capture(),
            report,
            ct
        );
        return report;
    }

    private async Task RepairOutputAsync(RunContext ctx, CancellationToken ct)
    {
        if (
            _repair?.Enabled != true
            || ctx.A.Mode == WorkRequestModes.Analyze
            || ctx.Report.Result?.Status == "blocked"
        )
            return;

        // Close the original physical invocation before recording separately billed repair invocations.
        await CaptureCostAsync(ctx.State, RunStatusLabels.Completed);
        ctx.State.RepairStarted = true;
        var repaired = await _repair!.RunAsync(RepairRequestFor(ctx), ct);
        ctx.Run.RecordRepairSummary(JsonSerializer.Serialize(repaired));
        ctx.Decision = repaired.Decision ?? ctx.Decision;
        if (!repaired.Passed)
            throw await FailAsync(
                ctx.State,
                RunFailureKind.RepairStopped,
                "Self-repair stopped: " + repaired.Outcome,
                ctx.ResultJson
            );

        var report = await ValidateWorkspaceAsync(ctx, ct);
        ctx.Report = report;
        ctx.ResultJson = await ReadResultJsonAsync(ctx.Workspace.Path, ct);
        ctx.Changes = await EvaluateChangesAsync(ctx, ct);
        if (
            !report.Passed
            || report.Result is null
            || ctx.Changes?.Verdict.Decision == PolicyDecision.Denied
        )
            throw await FailAsync(
                ctx.State,
                RunFailureKind.RepairStopped,
                "Repaired output did not pass final contract/policy verification.",
                ctx.ResultJson
            );
    }

    private static RepairRequest RepairRequestFor(RunContext ctx)
    {
        var request = ctx.Request;
        var a = ctx.A;
        return new RepairRequest(
            request.Id,
            ctx.Run.Id,
            request.TenantId,
            request.ProjectId,
            null,
            a.PackageId,
            ctx.Workspace.Path,
            ctx.Workspace.BaseCommit,
            a.FilesScope,
            request.Title + "\n" + request.Description + "\n" + a.Plan,
            ctx.Decision,
            a.Settings?.Guardrails,
            a.Settings?.AllowNetwork,
            AllowEscalation: a.Escalation < MaxEscalations
        );
    }

    private async Task EnsureCompletedAsync(RunContext ctx)
    {
        var result = ctx.Result;
        if (string.Equals(result.Status, "completed", StringComparison.Ordinal))
            return;

        var detail =
            result.Blockers.Count > 0 ? string.Join("; ", result.Blockers) : result.Summary;
        var kind =
            string.Equals(result.Status, "blocked", StringComparison.Ordinal)
                ? RunFailureKind.ReportedBlocked
            : _repair?.Enabled == true ? RunFailureKind.RepairStopped
            : RunFailureKind.ReportedFailed;
        throw await FailAsync(
            ctx.State,
            kind,
            $"AI reported status '{result.Status}': {detail}",
            ctx.ResultJson
        );
    }

    private async Task ReadPatchAsync(RunContext ctx, CancellationToken ct) =>
        ctx.Patch =
            ctx.Changes?.Patch
            ?? await File.ReadAllTextAsync(
                Path.Combine(ctx.Workspace.Path, ".ai-run", "changes.patch"),
                ct
            );

    // ---- secrets ----

    private async Task ScanSecretsAsync(RunContext ctx, CancellationToken ct)
    {
        if (_secretGuard is null)
            return;
        var findings = await _secretGuard.ScanAsync(
            ctx.Workspace.Path,
            ctx.Workspace.BaseCommit,
            ct
        );
        if (findings.Count == 0)
            return;

        var stored = JsonNode.Parse(ctx.ResultJson ?? "{}")!.AsObject();
        stored["secret_scan"] = JsonSerializer.SerializeToNode(
            new { action = _secretOptions.Action.ToString(), findings }
        );
        ctx.ResultJson = stored.ToJsonString();
        var operational = findings.Any(f =>
            f.RuleId.StartsWith("scan-", StringComparison.Ordinal)
            || f.RuleId.StartsWith("unscannable-", StringComparison.Ordinal)
        );
        if (_secretOptions.Action != SecretScanAction.Warn || operational)
        {
            await StopOnSecretsAsync(ctx, findings, operational, ct);
            return;
        }
        _logger.LogWarning(
            "WorkRequest {Id}: secret scan warning with {Count} finding(s)",
            ctx.Request.Id,
            findings.Count
        );
    }

    private async Task StopOnSecretsAsync(
        RunContext ctx,
        IReadOnlyList<SecretFinding> findings,
        bool operational,
        CancellationToken ct
    )
    {
        var error = await FailAsync(
            ctx.State,
            RunFailureKind.SecretDetected,
            new SecretDetectedException(findings).Message,
            ctx.ResultJson
        );
        if (
            _secretOptions.Action == SecretScanAction.RequireApproval
            && !operational
            && _approvals is not null
        )
        {
            await _approvals.RequestPlanAsync(
                ctx.Request,
                "Remove detected secrets and rerun validation. Approval authorizes remediation, not publication of the secret.\n"
                    + JsonSerializer.Serialize(findings),
                ct
            );
            throw new ApprovalPausedException();
        }
        throw error;
    }

    // ---- diff, review, completion ----

    private async Task PrepareDiffAndReviewAsync(RunContext ctx, CancellationToken ct)
    {
        var a = ctx.A;
        var workspace = ctx.Workspace;
        ctx.ValidatedSummary = SecretRedactor.Truncate(_redactor.Redact(ctx.Result.Summary), 1000);
        ctx.Diff = new DiffApprovalPayload(workspace.BaseCommit, ctx.Patch, ctx.ValidatedSummary)
        {
            FilesScope = a.FilesScope,
            PolicyViolations = ctx.Changes?.Verdict.Violations,
        };
        if (a.Settings?.RequireIndependentReview != true)
            return;

        await ReviewAsync(
            new ReviewSubject(ctx.Request, workspace, ctx.Result, ctx.Decision, ctx.Diff),
            a.Settings,
            ct
        );
        ctx.Diff = ctx.Diff with { IndependentReviewPassed = true };
    }

    private async Task CompleteRunAsync(RunContext ctx, CancellationToken ct)
    {
        var run = ctx.Run;
        await CaptureCostAsync(ctx.State, RunStatusLabels.Completed);
        run.Complete(ctx.ResultJson ?? string.Empty);
        await _repo.UpdateRunAsync(run, CancellationToken.None);
        if (_memorySuggestions != null)
            await _memorySuggestions.SuggestRecoveredAsync(
                ctx.Request.Id,
                run.Id,
                ctx.Workspace.BaseCommit,
                ct
            );
        await CompleteRoutingLogAsync(ctx.State, RoutingOutcome.Succeeded, null);
        _logger.LogInformation(
            "WorkRequest {Id} run {RunId} completed via {Cli} ({Tier})",
            ctx.Request.Id,
            run.Id,
            ctx.Decision.Cli,
            ctx.Decision.Tier
        );
    }

    // Diff gate executes only AFTER output validation and BEFORE WorkRequest is finalized.
    // The immutable patch and base commit are stored for human review. A resumed job must NOT
    // rerun the CLI (it would produce a different diff).
    private async Task RequestDiffApprovalIfNeededAsync(RunContext ctx, CancellationToken ct)
    {
        if (!RequiresDiffApproval(ctx))
            return;
        var patch = ctx.Patch;
        var result = ctx.Result;
        if (patch.Length == 0 && result.FilesChanged.Count == 0)
            return;
        if (string.IsNullOrWhiteSpace(patch))
            throw new InvalidOperationException(
                "Cannot approve an empty diff with reported changes."
            );

        await _approvals!.RequestDiffAsync(ctx.Request, ctx.Diff, DiffApprovalReasons(ctx), ct);
        throw new ApprovalPausedException();
    }

    private bool RequiresDiffApproval(RunContext ctx) =>
        _approvals is not null
        && (
            _approvalPolicy?.Enabled == true
            || ctx.A.Settings?.RequireHumanApproval == true
            || ctx.Changes?.Verdict.Decision == PolicyDecision.NeedsApproval
        );

    private string[] DiffApprovalReasons(RunContext ctx)
    {
        var patchLines = ctx.Patch.Split('\n');
        var added = patchLines.Count(line => line.StartsWith('+') && !line.StartsWith("+++"));
        var deleted = patchLines.Count(line => line.StartsWith('-') && !line.StartsWith("---"));
        var result = ctx.Result;
        var summary = new DiffSummary(
            result.FilesChanged.Select(f => f.Path).ToArray(),
            added,
            deleted,
            result.FilesChanged.Count(f => f.Change == "deleted")
        );
        var tier = ctx.Decision.Tier.ToString();
        var complexity = tier.Length > 1 && char.IsDigit(tier[1]) ? Math.Max(1, tier[1] - '0') : 1;
        var assessment =
            _approvalPolicy?.Evaluate(summary, complexity)
            ?? new ApprovalAssessment(true, new[] { "project_human_review" });
        // Conservative default: even small validated diffs wait for human review before completion.
        // Policy findings are attached to explain especially risky changes.
        return (assessment.Required ? assessment.Reasons : new[] { "diff_review" })
            .Concat(
                ctx.Changes?.Verdict.Violations.Select(v => "guardrail:" + v.Rule)
                    ?? Array.Empty<string>()
            )
            .Distinct()
            .ToArray();
    }

    private async Task<string> PublishAsync(RunContext ctx, CancellationToken ct)
    {
        var diff = ctx.Diff;
        var settings = ctx.A.Settings;
        if (settings?.OpenPullRequest == true && !string.IsNullOrWhiteSpace(diff.Patch))
            await _publisher!.PublishAsync(ctx.Request, diff, settings, ct);
        else if (
            _changeGuard is not null
            && _reviewWorkspaces is not null
            && !string.IsNullOrWhiteSpace(diff.Patch)
        )
            await RetainReviewedDiffAsync(ctx.Request, diff, ct);
        return ctx.ValidatedSummary;
    }

    private async Task PreserveRepairSummaryAsync(RunState state, Guid workRequestId)
    {
        if (!state.RepairStarted || state.Run.RepairSummaryJson is not null)
            return;
        var stored = (await _repo.GetRunsAsync(workRequestId, CancellationToken.None)).Single(r =>
            r.Id == state.Run.Id
        );
        if (stored.RepairSummaryJson is { } json)
            state.Run.RecordRepairSummary(json);
    }
}
