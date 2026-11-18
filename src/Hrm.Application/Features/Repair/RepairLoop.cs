using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Features.Guardrails;
using Hrm.Domain.Tasks;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Repair;

/// <summary>Bounded, measured repairs. Provider retries never restart this loop or create unaccounted invocations.</summary>
public sealed class RepairLoop(
    IOptions<RepairPolicy> options,
    IRepairValidator validator,
    IValidationFailureSummarizer summarizer,
    IRepairWorkspaceInspector inspector,
    IRunResultValidator contract,
    IWorkspaceChangeGuard changeGuard,
    IDispatchCostRunner runner,
    IRepairHistory history,
    ICostCalculator costs,
    IModelRouter router,
    IAgentPrompts prompts,
    IOutputRedactor redactor,
    IRunArtifactCapture? artifacts = null,
    IPromptContextBuilder? projectContext = null
) : IRepairLoop
{
    private readonly RepairPolicy _policy = options.Value;
    public bool Enabled => _policy.Enabled;

    public async Task<RepairSummary> RunAsync(RepairRequest request, CancellationToken ct)
    {
        _policy.Validate();
        if (!Enabled)
            return new(true, "Disabled", 0, 0, 0);
        if (request.ParentRunId is null)
            return new(false, "HistoryUnavailable", 0, 0, 0);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(_policy.TotalTimeoutSeconds));
        var run = new RepairRun(request, deadline.Token);
        try
        {
            return await RunAttemptsAsync(run);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return await AbortAsync(run, "Timeout");
        }
        catch (OperationCanceledException)
        {
            await AbortAsync(run, "Cancelled");
            throw;
        }
        catch (BudgetExceededException)
        {
            return await AbortAsync(run, "BudgetExceeded");
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // No raw exception/log/response is copied into history or prompts.
            return await AbortAsync(run, "InfrastructureFailure");
        }
    }

    /// <summary>Trạng thái của một lần sửa: ngân sách đã tính, lượt đang mở, mốc đo ban đầu và kết quả kiểm chứng gần nhất.</summary>
    private sealed class RepairRun(RepairRequest request, CancellationToken token)
    {
        public RepairRequest Request { get; } = request;
        public CancellationToken Token { get; } = token;
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public int Attempts { get; set; }
        public long ChargedTokens { get; set; }
        public decimal ChargedCost { get; set; }
        public Guid? Active { get; set; }
        public RoutingDecision Decision { get; set; } = request.Decision;
        public ValidationFailureSummary Failure { get; set; } = new("", "", false, "Unknown");
        public string Memory { get; set; } = "";
        public RepairInspection Baseline { get; set; } = null!;
        public string ProtectedFingerprint { get; set; } = "";
        public RepairVerification Verification { get; set; } = null!;
        public int? InitialTests { get; set; }
        public int? InitialExecuted { get; set; }
        public string PreviousPatch { get; set; } = "";
        public int AttemptLimit { get; set; }
    }

    private TimeSpan Remaining(RepairRun s) =>
        TimeSpan.FromSeconds(
            Math.Max(0.001, _policy.TotalTimeoutSeconds - s.Clock.Elapsed.TotalSeconds)
        );

    private async Task<RepairSummary> RunAttemptsAsync(RepairRun s)
    {
        if (await PrepareAsync(s) is { } early)
            return early;
        for (var index = 1; index <= s.AttemptLimit; index++)
        {
            s.Token.ThrowIfCancellationRequested();
            if (await AttemptAsync(s, index) is { } final)
                return final;
        }
        return await FinishAsync(s, false, "AttemptLimit");
    }

    // ---- đo ban đầu ----

    /// <summary>Đo trạng thái trước khi sửa; trả kết quả cuối nếu không cần/không thể sửa.</summary>
    private async Task<RepairSummary?> PrepareAsync(RepairRun s)
    {
        var request = s.Request;
        if (await MeasureBaselineAsync(s) is { } early)
            return early;
        s.InitialTests = s.Verification.TotalTests;
        s.InitialExecuted = s.Verification.ExecutedTests;
        if (s.Baseline.Verdict.Decision != PolicyDecision.Allowed)
            return await FinishAsync(s, false, "PolicyViolation");
        s.PreviousPatch = Hash(s.Baseline.Patch);
        s.AttemptLimit = Math.Min(_policy.MaxAttempts, request.MaxAttempts ?? _policy.MaxAttempts);
        return s.AttemptLimit < 1 ? await FinishAsync(s, false, "RunLimit") : null;
    }

    private async Task<RepairSummary?> MeasureBaselineAsync(RepairRun s)
    {
        var request = s.Request;
        var token = s.Token;
        s.Memory =
            projectContext != null
            && prompts.Get("repair").RequiredVariables.Contains("memory_block")
                ? await projectContext.BuildAsync(
                    new(
                        request.WorkRequestId,
                        request.WorkspacePath,
                        request.BaseCommit,
                        request.OriginalTask
                    ),
                    token
                )
                : "";
        s.Baseline = await inspector.InspectAsync(request, token);
        s.ProtectedFingerprint = s.Baseline.ProtectedFingerprint;
        s.Verification = await validator.VerifyAsync(
            request.WorkspacePath,
            Remaining(s),
            request.AllowNetwork,
            token
        );
        await RunDiagnosticsCapture.ValidationAsync(
            artifacts,
            new(
                request.TenantId,
                request.ProjectId,
                request.WorkRequestId,
                request.ParentRunId!.Value
            ),
            s.Verification,
            token
        );
        var afterValidation = await inspector.InspectAsync(request, token);
        if (
            afterValidation.ProtectedFingerprint != s.ProtectedFingerprint
            || afterValidation.Patch != s.Baseline.Patch
        )
            return await FinishAsync(s, false, "ValidationMutation");
        if (s.Verification.Passed)
            return await FinishAsync(s, true, "Passed");
        s.Failure = summarizer.Summarize(s.Verification, _policy.MaxSummaryChars);
        return s.Failure.Repairable ? null : await FinishAsync(s, false, s.Failure.Kind);
    }

    // ---- một lượt sửa ----

    /// <summary>Một lượt sửa; trả kết quả cuối khi dừng, null khi cần thử lượt tiếp theo.</summary>
    private async Task<RepairSummary?> AttemptAsync(RepairRun s, int index)
    {
        var request = s.Request;
        if (_policy.EscalateLastAttempt && request.AllowEscalation && index == s.AttemptLimit)
            s.Decision = router.Escalate(request.Decision) ?? request.Decision;
        var decision = s.Decision;
        var estimate = Math.Max(
            0.000001m,
            costs.EstimateRun(decision.Cli, decision.Model, decision.Tier)
        );
        if (
            s.ChargedTokens > _policy.MaxTokens - _policy.ReserveTokensPerAttempt
            || s.ChargedCost + estimate > _policy.MaxCostUsd
        )
            return await FinishAsync(s, false, "BudgetExceeded");
        var rendered = RenderPrompt(s);
        if (rendered.Text.Length > _policy.MaxPromptChars)
            return await FinishAsync(s, false, "PromptLimit");
        if (request.AdmitInvocation is not null && !request.AdmitInvocation())
            return await FinishAsync(s, false, "RunLimit");
        s.Attempts++;
        s.Active = await history.StartAsync(request, index, decision, s.Failure, s.Token);
        s.ChargedTokens += _policy.ReserveTokensPerAttempt;
        s.ChargedCost += estimate;
        var cli = await InvokeAsync(s, rendered);
        var usage = await history.UsageAsync(request, cli.AgentRunId, CancellationToken.None);
        // Reservations remain charged when usage is absent; never treat unknown billing as free.
        if (usage.Tokens is { } tokens)
            s.ChargedTokens += Math.Max(0, tokens - _policy.ReserveTokensPerAttempt);
        if (usage.CostUsd is { } usd)
            s.ChargedCost += Math.Max(0, usd - estimate);
        return await EvaluateAsync(s, cli, usage);
    }

    private RenderedPrompt RenderPrompt(RepairRun s)
    {
        var request = s.Request;
        var variables = new Dictionary<string, string>
        {
            ["package_id"] = UntrustedData.Header(request.PackageId),
            ["instruction"] = UntrustedData.Instruction,
            ["boundary"] = "REPAIR-" + Guid.NewGuid().ToString("N"),
            ["task"] = prompts.EncodeData(Limit(redactor.Redact(request.OriginalTask), 3000)),
            ["patch"] = prompts.EncodeData(Limit(redactor.Redact(s.Baseline.Patch), 5000)),
            ["failure"] = prompts.EncodeData(s.Failure.Summary),
        };
        if (prompts.Get("repair").RequiredVariables.Contains("memory_block"))
            variables["memory_block"] = s.Memory;
        return prompts.Render("repair", variables);
    }

    private async Task<AiCliResult> InvokeAsync(RepairRun s, RenderedPrompt rendered)
    {
        var request = s.Request;
        var decision = s.Decision;
        var invocation = prompts.ApplyProfile(
            "repair",
            rendered,
            new AiCliRequest(
                decision.Cli,
                decision.Model,
                rendered.Text,
                request.WorkspacePath,
                Remaining(s),
                ExecutionHints: new SandboxHint(
                    decision.Tier,
                    SandboxSensitivity.FromRoutingReasons(decision.Reasons),
                    request.AllowNetwork
                )
            )
        );
        return await runner.RunAsync(
            invocation,
            new DispatchCostContext(
                request.WorkRequestId,
                request.PlanId,
                request.PackageId,
                decision.Tier,
                request.ProjectId,
                TriggerSource: RunTriggerSources.Repair
            ),
            s.Token
        );
    }

    /// <summary>Đánh giá kết quả một lượt sửa: chính sách, tiến trình, hợp đồng, kiểm chứng và số test.</summary>
    private async Task<RepairSummary?> EvaluateAsync(
        RepairRun s,
        AiCliResult cli,
        RepairUsage usage
    )
    {
        var request = s.Request;
        var inspected = await inspector.InspectAsync(request, s.Token);
        if (
            inspected.Verdict.Decision != PolicyDecision.Allowed
            || inspected.ProtectedFingerprint != s.ProtectedFingerprint
        )
        {
            await changeGuard.RestoreAsync(
                request.WorkspacePath,
                request.BaseCommit,
                CancellationToken.None
            );
            return await EndAsync(s, "PolicyViolation", false, usage);
        }
        if (cli.ProviderFailure is not null)
            return await EndAsync(s, "ProviderFailure", false, usage);
        if (cli.TimedOut || cli.ExitCode != 0)
            return await EndAsync(s, cli.TimedOut ? "Timeout" : "InvocationFailed", false, usage);
        if (Hash(inspected.Patch) == s.PreviousPatch)
            return await EndAsync(s, "NoProgress", false, usage);
        return await VerifyAttemptAsync(s, cli, inspected, usage);
    }

    private async Task<RepairSummary?> VerifyAttemptAsync(
        RepairRun s,
        AiCliResult cli,
        RepairInspection inspected,
        RepairUsage usage
    )
    {
        var request = s.Request;
        var token = s.Token;
        var report = await contract.ValidateAsync(
            new RunValidationInput(
                request.WorkspacePath,
                request.BaseCommit,
                request.FilesScope,
                request.PackageId,
                EnforceScope: false
            ),
            token
        );
        if (!report.Passed || report.Result is null || report.Result.Status == "blocked")
            return await EndAsync(s, "ContractViolation", false, usage);
        s.Verification = await validator.VerifyAsync(
            request.WorkspacePath,
            Remaining(s),
            request.AllowNetwork,
            token
        );
        await RunDiagnosticsCapture.ValidationAsync(
            artifacts,
            cli.Capture(),
            new { Contract = report, Verification = s.Verification },
            token
        );
        var verifiedChanges = await inspector.InspectAsync(request, token);
        if (
            verifiedChanges.ProtectedFingerprint != s.ProtectedFingerprint
            || verifiedChanges.Patch != inspected.Patch
            || verifiedChanges.Verdict.Decision != PolicyDecision.Allowed
        )
            return await EndAsync(s, "ValidationMutation", false, usage);
        if (TestCountReduced(s))
            return await EndAsync(s, "TestCountReduced", false, usage);
        return await RecordOutcomeAsync(s, inspected, usage);
    }

    private static bool TestCountReduced(RepairRun s) =>
        s.InitialTests is { } minimum
            && (s.Verification.TotalTests is null || s.Verification.TotalTests < minimum)
        || s.InitialExecuted is { } executed
            && (s.Verification.ExecutedTests is null || s.Verification.ExecutedTests < executed);

    /// <summary>Ghi kết quả lượt sửa rồi quyết định dừng hay thử tiếp theo trạng thái kiểm chứng và ngân sách.</summary>
    private async Task<RepairSummary?> RecordOutcomeAsync(
        RepairRun s,
        RepairInspection inspected,
        RepairUsage usage
    )
    {
        var verification = s.Verification;
        var next = summarizer.Summarize(verification, _policy.MaxSummaryChars);
        var same = next.Signature == s.Failure.Signature;
        s.Failure = next;
        var outcome =
            verification.Passed ? "Passed"
            : !next.Repairable ? next.Kind
            : same ? "NoProgress"
            : "ValidationFailed";
        await history.CompleteAsync(
            s.Request,
            new(
                s.Active!.Value,
                usage.InvocationRunId,
                outcome,
                usage.Tokens,
                usage.CostUsd,
                s.Failure.Signature,
                s.Failure.Summary
            ),
            CancellationToken.None
        );
        s.Active = null;
        if (verification.Passed)
            return await FinishAsync(s, true, "Passed");
        if (outcome != "ValidationFailed")
            return await FinishAsync(s, false, outcome);
        if (usage.Tokens is null || usage.CostUsd is null)
            return await FinishAsync(s, false, "UnknownUsage");
        if (s.ChargedTokens >= _policy.MaxTokens || s.ChargedCost >= _policy.MaxCostUsd)
            return await FinishAsync(s, false, "BudgetExceeded");
        s.Baseline = inspected;
        s.PreviousPatch = Hash(inspected.Patch);
        return null;
    }

    // ---- kết thúc ----

    private async Task<RepairSummary> FinishAsync(RepairRun s, bool passed, string outcome)
    {
        var summary = new RepairSummary(passed, outcome, s.Attempts, s.ChargedTokens, s.ChargedCost)
        {
            Decision = s.Decision,
        };
        await history.SummarizeAsync(s.Request, summary, CancellationToken.None);
        return summary;
    }

    private async Task<RepairSummary> EndAsync(
        RepairRun s,
        string outcome,
        bool passed,
        RepairUsage usage
    )
    {
        await history.CompleteAsync(
            s.Request,
            new(
                s.Active!.Value,
                usage.InvocationRunId,
                outcome,
                usage.Tokens,
                usage.CostUsd,
                s.Failure.Signature,
                s.Failure.Summary
            ),
            CancellationToken.None
        );
        s.Active = null;
        return await FinishAsync(s, passed, outcome);
    }

    private async Task<RepairSummary> AbortAsync(RepairRun s, string outcome)
    {
        if (s.Active is { } id)
        {
            await history.CompleteAsync(
                s.Request,
                new(id, null, outcome, null, null, s.Failure.Signature, s.Failure.Summary),
                CancellationToken.None
            );
            s.Active = null;
        }
        return await FinishAsync(s, false, outcome);
    }

    private static string Hash(string patch) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(patch)));

    private static string Limit(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
