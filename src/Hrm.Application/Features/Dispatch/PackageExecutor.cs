using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Candidates;
using Hrm.Application.Features.Prompts;
using Hrm.Application.Features.Security;
using Hrm.Application.Features.WorkRequests.Execution;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static Hrm.Application.Features.Dispatch.PackageText;

namespace Hrm.Application.Features.Dispatch;

/// <summary>
/// Chạy một work package từ đầu đến cuối: định tuyến → worktree → CLI → validate contract → review gate → vòng sửa/leo tier.
///
/// Chính sách (director/model-registry.md, director/output-contract.md, documentation/plans/003):
/// <list type="bullet">
/// <item>Tối đa <see cref="DispatchOptions.MaxRunsPerPackage"/> lượt chạy implementer (mặc định 3).</item>
/// <item>Reviewer từ chối: vòng sửa tiếp tục trên NHÁNH CŨ ở cùng tier; từ chối lần thứ <see cref="DispatchOptions.MaxRejectionsPerTier"/>
/// ở một tier ⇒ leo tier (làm lại từ nhánh gốc, kèm findings).</item>
/// <item>Lỗi timeout/contract/agent báo failed ⇒ leo tier một lần; lỗi hạ tầng (CLI thoát lỗi, không có CLI) ⇒ không leo.</item>
/// <item>Hết tier (T4 hoặc trần của project) ⇒ Blocked để chuyển người.</item>
/// </list>
/// Mã chia theo trách nhiệm: file này giữ vòng chạy/leo tier và kết quả; <c>PackageExecutor.Attempt.cs</c> là
/// một lượt chạy trong workspace; <see cref="PackageRouter"/> chọn tier; <see cref="PackageReviewGate"/> chạy review.
/// </summary>
public sealed partial class PackageExecutor : IPackageExecutor, ICandidateRunner
{
    private readonly IModelRouter _router;
    private readonly PackageRouter _routing;
    private readonly PackageReviewGate _reviewGate;
    private readonly IWorkspaceProvisioner _provisioner;
    private readonly IAiCliRunner _runner;
    private readonly IRunResultValidator _validator;
    private readonly IWorkspaceGit _git;
    private readonly DispatchOptions _options;
    private readonly ILogger<PackageExecutor> _logger;
    private readonly IDispatchCostRunner? _costRunner;
    private readonly IOutputRedactor _redactor;
    private readonly IWorkspaceSecretGuard? _secretGuard;
    private readonly SecretScanOptions _secretOptions;
    private readonly IWorkspaceChangeGuard? _changeGuard;
    private readonly IAgentPrompts _prompts;
    private readonly IProviderResilience? _providerResilience;
    private readonly IRepairLoop? _repair;
    private readonly ITenantContext? _tenant;
    private readonly IRunArtifactCapture? _artifacts;
    private readonly IPromptContextBuilder? _projectContext;
    private readonly IMemorySuggestionService? _memorySuggestions;

    private readonly CandidateCoordinator? _candidates;
    private readonly IRepairValidator? _candidateValidator;
    private readonly IRepairWorkspaceInspector? _candidateInspector;
    private readonly IIntegrationVerifier? _candidateLint;
    private readonly CandidatePolicy _candidatePolicy;

    public PackageExecutor(
        IModelRouter router,
        IWorkspaceProvisioner provisioner,
        IAiCliRunner runner,
        IRunResultValidator validator,
        IPackageReviewer reviewer,
        IWorkspaceGit git,
        IOptions<DispatchOptions> options,
        ILogger<PackageExecutor> logger,
        ICliAvailability? availability = null,
        IDispatchCostRunner? costRunner = null,
        IOutputRedactor? redactor = null,
        IWorkspaceSecretGuard? secretGuard = null,
        IOptions<SecretScanOptions>? secretOptions = null,
        IWorkspaceChangeGuard? changeGuard = null,
        IAgentPrompts? prompts = null,
        IProviderResilience? providerResilience = null,
        IRepairLoop? repair = null,
        ITenantContext? tenant = null,
        IRunArtifactCapture? artifacts = null,
        IPromptContextBuilder? projectContext = null,
        IMemorySuggestionService? memorySuggestions = null,
        CandidateCoordinator? candidates = null,
        IRepairValidator? candidateValidator = null,
        IRepairWorkspaceInspector? candidateInspector = null,
        IIntegrationVerifier? candidateLint = null,
        IOptions<CandidatePolicy>? candidatePolicy = null
    )
    {
        _candidates = candidates;
        _candidateValidator = candidateValidator;
        _candidateInspector = candidateInspector;
        _candidateLint = candidateLint;
        _candidatePolicy = candidatePolicy?.Value ?? new();
        _router = router;
        _redactor = redactor ?? new DefaultOutputRedactor();
        _secretGuard = secretGuard;
        _secretOptions = secretOptions?.Value ?? new();
        _changeGuard = changeGuard;
        _prompts = prompts ?? AgentPrompts.Default;
        _providerResilience = providerResilience;
        _repair = repair;
        _tenant = tenant;
        _artifacts = artifacts;
        _projectContext = projectContext;
        _memorySuggestions = memorySuggestions;
        _provisioner = provisioner;
        _runner = runner;
        _validator = validator;
        _git = git;
        _options = options.Value;
        _logger = logger;
        _costRunner = costRunner;
        _routing = new PackageRouter(
            router,
            availability,
            includeCostContext: costRunner is not null
        );
        _reviewGate = new PackageReviewGate(reviewer, git, _options, logger);
    }

    public async Task<PackageOutcome> ExecuteAsync(
        PackageExecutionRequest request,
        CancellationToken ct
    )
    {
        using var providerOperation = _providerResilience?.BeginOperation();
        ArgumentNullException.ThrowIfNull(request);
        if (PreflightBlock(request) is { } blocked)
            return blocked;

        var (decision, unrouted) = await RouteOrBlockAsync(request, ct);
        if (unrouted is not null)
            return unrouted;

        var (count, notRunnable) = CountCandidates(request, decision!);
        if (notRunnable is not null)
            return notRunnable;
        if (count > 1)
            return await _candidates!.ExecuteAsync(request, decision!, count, this, ct);

        var outcome = await ExecuteSingleAsync(request, decision!, false, ct);
        return ShouldRetryWithCandidates(request, outcome)
            ? await _candidates!.ExecuteAsync(
                request,
                decision!,
                _candidatePolicy.MaxCandidates,
                this,
                ct
            )
            : outcome;
    }

    public async Task<PackageOutcome> RunAsync(CandidateExecution candidate, CancellationToken ct)
    {
        using var operation = _providerResilience?.BeginOperation();
        if (
            _candidateValidator is null
            || _candidateInspector is null
            || _candidateLint is null
            || _changeGuard is null
            || _secretGuard is null
            || _costRunner is null
            || _providerResilience is null
        )
            return Early(
                candidate.Request.Package,
                PackageOutcomeStatus.Blocked,
                "Best-of-N requires independent validation, guardrails, secret scan, provider gates and accounting."
            );
        return await ExecuteSingleAsync(candidate.Request, candidate.Decision, true, ct);
    }

    private PackageOutcome? PreflightBlock(PackageExecutionRequest request)
    {
        var package = request.Package;
        if (ReviewExecutionContext.Current is not null && !request.RequireHostVerification)
            return Early(
                package,
                PackageOutcomeStatus.Blocked,
                "Review requires host-owned verification."
            );
        if (request.RequireHostVerification && !HasHostVerificationServices())
            return Early(
                package,
                PackageOutcomeStatus.Blocked,
                "Review verification/accounting services are unavailable."
            );
        return null;
    }

    private bool HasHostVerificationServices() =>
        _candidateValidator is not null
        && _changeGuard is not null
        && _secretGuard is not null
        && _costRunner is not null
        && _providerResilience is not null;

    private async Task<(RoutingDecision? Decision, PackageOutcome? Blocked)> RouteOrBlockAsync(
        PackageExecutionRequest request,
        CancellationToken ct
    )
    {
        var package = request.Package;
        RoutingDecision decision;
        try
        {
            decision = await _routing.RouteAsync(request, ct).ConfigureAwait(false);
        }
        catch (NoAvailableCliException ex)
        {
            return Unrouted(package, $"Không có AI CLI khả dụng: {ex.Message}");
        }
        catch (RoutingPolicyException ex)
        {
            return Unrouted(package, $"Chính sách project chặn package: {ex.Message}");
        }

        var floor = PackageRouter.Floor(package);
        if (decision.Tier >= floor)
            return (decision, null);
        return Unrouted(
            package,
            $"Tier tối thiểu {floor} của package không đạt được (định tuyến cho {decision.Tier}; trần tier/chính sách của project)."
        );
    }

    private static (RoutingDecision?, PackageOutcome?) Unrouted(
        WorkPackage package,
        string reason
    ) => (null, Early(package, PackageOutcomeStatus.Blocked, reason));

    private (int Count, PackageOutcome? Blocked) CountCandidates(
        PackageExecutionRequest request,
        RoutingDecision decision
    )
    {
        var package = request.Package;
        int count;
        try
        {
            count = request.RequireHostVerification
                ? 1
                : _candidates?.Count(package, decision) ?? 1;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return (0, Early(package, PackageOutcomeStatus.Blocked, Safe(ex.Message)));
        }
        if (package.Candidates > 1 && _candidates is null)
            return (
                0,
                Early(package, PackageOutcomeStatus.Blocked, "Best-of-N services are unavailable.")
            );
        return (count, null);
    }

    private bool ShouldRetryWithCandidates(
        PackageExecutionRequest request,
        PackageOutcome outcome
    ) =>
        !request.RequireHostVerification
        && _candidates is not null
        && _candidatePolicy.Enabled
        && _candidatePolicy.AfterRepairFailure
        && _candidatePolicy.MaxCandidates > 1
        && outcome.Status == PackageOutcomeStatus.Failed
        && outcome.Reason?.StartsWith("Self-repair stopped:", StringComparison.Ordinal) == true;

    private async Task<PackageOutcome> ExecuteSingleAsync(
        PackageExecutionRequest request,
        RoutingDecision decision,
        bool candidateMode,
        CancellationToken ct
    )
    {
        var state = new PackageRunState { Decision = decision, CandidateMode = candidateMode };
        while (true)
        {
            PackageAttempt attempt;
            try
            {
                attempt = await InvokeAttemptWithResilienceAsync(request, state, ct);
            }
            catch (ProviderExecutionException ex)
            {
                return Build(
                    request,
                    state,
                    PackageOutcomeStatus.Failed,
                    OutcomeBody.Reason(ex.Message)
                );
            }

            if (Settle(request, state, attempt) is { } outcome)
                return outcome;
        }
    }

    private Task<PackageAttempt> InvokeAttemptWithResilienceAsync(
        PackageExecutionRequest request,
        PackageRunState state,
        CancellationToken ct
    ) =>
        _providerResilience is null
            ? InvokeAttemptAsync(request, state, state.Decision, ct)
            : _providerResilience.ExecuteAsync(
                "implementer",
                state.Decision,
                (actual, token) => InvokeAttemptAsync(request, state, actual, token),
                _costRunner is null
                    ? null
                    : (wait, token) =>
                        _costRunner.SetProviderWaitAsync(request.WorkRequestId, wait, token),
                ct
            );

    private Task<PackageAttempt> InvokeAttemptAsync(
        PackageExecutionRequest request,
        PackageRunState state,
        RoutingDecision actual,
        CancellationToken ct
    )
    {
        if (state.Runs >= _options.EffectiveMaxRunsPerPackage)
            return Task.FromResult(
                new PackageAttempt(
                    PackageAttemptKind.Blocked,
                    "Package run limit exhausted before provider retry.",
                    RunFailureKind.Other
                )
            );
        if (request.Budget is { } budget && !budget.TryConsume())
            return Task.FromResult(
                new PackageAttempt(
                    PackageAttemptKind.Blocked,
                    $"Hết ngân sách {budget.Limit} lượt chạy của plan; cần người quyết định.",
                    RunFailureKind.BudgetExceeded
                )
            );
        state.Decision = actual;
        state.Runs++;
        var package = request.Package;
        var branch = state.Runs == 1 ? package.Branch : $"{package.Branch}-r{state.Runs}";
        return RunAttemptAsync(request, state, branch, ct);
    }

    /// <summary>Đổi một lượt chạy thành kết quả cuối, hoặc <c>null</c> khi cần chạy tiếp (vòng sửa/leo tier).</summary>
    private PackageOutcome? Settle(
        PackageExecutionRequest request,
        PackageRunState state,
        PackageAttempt attempt
    )
    {
        if (state.CandidateMode && attempt.Kind != PackageAttemptKind.Accepted)
            return Build(request, state, CandidateStatus(attempt.Kind), OutcomeBody.Of(attempt));

        switch (attempt.Kind)
        {
            case PackageAttemptKind.Accepted:
                state.LastFindings = attempt.Findings ?? state.LastFindings;
                return Build(
                    request,
                    state,
                    PackageOutcomeStatus.Accepted,
                    OutcomeBody.Of(attempt) with
                    {
                        Text = null,
                    }
                );
            case PackageAttemptKind.Blocked:
                return Build(request, state, PackageOutcomeStatus.Blocked, OutcomeBody.Of(attempt));
            case PackageAttemptKind.Rejected:
                return SettleRejected(request, state, attempt);
            default:
                return SettleFailed(request, state, attempt);
        }
    }

    private static PackageOutcomeStatus CandidateStatus(PackageAttemptKind kind) =>
        kind == PackageAttemptKind.Rejected ? PackageOutcomeStatus.Rejected
        : kind == PackageAttemptKind.Blocked ? PackageOutcomeStatus.Blocked
        : PackageOutcomeStatus.Failed;

    private PackageOutcome? SettleRejected(
        PackageExecutionRequest request,
        PackageRunState state,
        PackageAttempt attempt
    )
    {
        state.Rejections++;
        state.RejectionsAtTier++;
        state.LastFindings = attempt.Findings;
        var failure = attempt.Reason ?? "Reviewer từ chối.";
        state.Feedback = PackageReviewGate.FormatFindings(attempt.Findings);

        if (
            state.RejectionsAtTier < _options.EffectiveMaxRejectionsPerTier
            && state.Runs < _options.EffectiveMaxRunsPerPackage
        )
        {
            // Vòng sửa: tiếp tục trên chính nhánh bị từ chối, cùng tier, kèm findings.
            state.FixBaseBranch = attempt.Branch;
            state.IsFixRound = true;
            _logger.LogInformation(
                "Package {Package}: reviewer từ chối (lần {N} ở {Tier}); vòng sửa trên {Branch}",
                request.Package.Id,
                state.RejectionsAtTier,
                state.Decision.Tier,
                attempt.Branch
            );
            return null;
        }
        return Escalate(request, state, new(attempt, failure, PackageOutcomeStatus.Rejected));
    }

    private PackageOutcome? SettleFailed(
        PackageExecutionRequest request,
        PackageRunState state,
        PackageAttempt attempt
    )
    {
        if (!CanEscalate(attempt.FailureKind))
            return Build(
                request,
                state,
                PackageOutcomeStatus.Failed,
                OutcomeBody.WithoutResult(attempt)
            );

        var failure = attempt.Reason ?? "Run không đạt.";
        state.Feedback = failure;
        return Escalate(request, state, new(attempt, failure, PackageOutcomeStatus.Failed));
    }

    /// <summary>Lần chạy không đạt cần leo tier: kết quả run, lý do và trạng thái cuối nếu hết lượt.</summary>
    private readonly record struct Setback(
        PackageAttempt Attempt,
        string Failure,
        PackageOutcomeStatus ExhaustedStatus
    );

    /// <summary>Leo tier: làm lại từ nhánh gốc ở tier cao hơn; trả kết quả cuối khi hết lượt/tier.</summary>
    private PackageOutcome? Escalate(
        PackageExecutionRequest request,
        PackageRunState state,
        Setback setback
    )
    {
        var (attempt, failure, exhaustedStatus) = setback;
        if (
            state.Escalations >= _options.EffectiveMaxEscalations
            || state.Runs >= _options.EffectiveMaxRunsPerPackage
        )
            return BuildStopped(
                request,
                state,
                exhaustedStatus,
                OutcomeBody.WithoutResult(attempt) with
                {
                    Text =
                        $"{failure} (đã chạy {state.Runs} lượt, leo tier {state.Escalations} lần; cần người xử lý)",
                }
            );

        var next = _router.Escalate(state.Decision);
        if (next is null)
            return BuildStopped(
                request,
                state,
                PackageOutcomeStatus.Blocked,
                OutcomeBody.WithoutResult(attempt) with
                {
                    Text =
                        $"{failure} (đã ở tier cao nhất cho phép {state.Decision.Tier}; chuyển người)",
                }
            );

        MoveToTier(request, state, next);
        return null;
    }

    private PackageOutcome BuildStopped(
        PackageExecutionRequest request,
        PackageRunState state,
        PackageOutcomeStatus status,
        OutcomeBody body
    ) => Build(request, state, status, body);

    private void MoveToTier(
        PackageExecutionRequest request,
        PackageRunState state,
        RoutingDecision next
    )
    {
        _logger.LogWarning(
            "Package {Package}: leo tier {From} -> {To}",
            request.Package.Id,
            state.Decision.Tier,
            next.Tier
        );
        state.Decision = next;
        state.Escalations++;
        state.RejectionsAtTier = 0;
        state.FixBaseBranch = null;
        state.LineageBaseCommit = null;
        state.IsFixRound = false;
    }

    /// <summary>Khớp <see cref="WorkRequestExecutionException.CanEscalate"/>: chỉ lỗi chất lượng mới đáng thử tier cao hơn.</summary>
    private static bool CanEscalate(RunFailureKind kind) =>
        kind
            is RunFailureKind.Timeout
                or RunFailureKind.ContractViolation
                or RunFailureKind.ReportedFailed;

    private PackageOutcome Build(
        PackageExecutionRequest request,
        PackageRunState state,
        PackageOutcomeStatus status,
        OutcomeBody body
    ) =>
        new(
            request.Package.Id,
            status,
            body.Text is null ? null : Safe(_redactor.Redact(body.Text)),
            body.Result is null ? null : OutputSanitizer.SanitizeResult(body.Result, _redactor),
            state.Decision.Tier.ToString(),
            state.Runs,
            body.Branch,
            state.Decision.Cli,
            state.Decision.Model,
            state.Escalations,
            state.ReviewRounds,
            state.Rejections,
            state.Clock.Elapsed,
            state.LastFindings,
            body.RepoPath
        )
        {
            PolicyViolations = state.PolicyViolations,
            CandidateScore = state.CandidateScore,
        };

    private static PackageOutcome Early(
        WorkPackage package,
        PackageOutcomeStatus status,
        string reason
    ) => new(package.Id, status, Safe(reason), null, package.Tier, 0, null);

    /// <summary>Phần thay đổi theo từng kiểu kết quả của <see cref="Build"/>: lý do, kết quả AI, nhánh, đường dẫn repo.</summary>
    private readonly record struct OutcomeBody(
        string? Text,
        RunResult? Result,
        string? Branch,
        string? RepoPath
    )
    {
        public static OutcomeBody Reason(string text) => new(text, null, null, null);

        public static OutcomeBody Of(PackageAttempt attempt) =>
            new(attempt.Reason, attempt.Result, attempt.Branch, attempt.RepoPath);

        /// <summary>Như <see cref="Of"/> nhưng bỏ kết quả AI (lượt chạy không đạt không được công bố kết quả).</summary>
        public static OutcomeBody WithoutResult(PackageAttempt attempt) =>
            new(attempt.Reason, null, attempt.Branch, attempt.RepoPath);
    }
}
