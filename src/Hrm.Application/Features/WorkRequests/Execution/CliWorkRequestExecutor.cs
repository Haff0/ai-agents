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

/// <summary>Why a run did not produce an acceptable result. Only some kinds justify retrying with a stronger model.</summary>
public enum RunFailureKind
{
    /// <summary>Not a model-quality problem (or unknown): never escalated.</summary>
    Other,

    /// <summary>Worktree could not be created.</summary>
    Workspace,

    /// <summary>CLI missing or could not be started.</summary>
    CliUnavailable,

    /// <summary>CLI exited non-zero (auth, quota, crash): a stronger model would not help.</summary>
    ExitCode,

    /// <summary>The model reported <c>blocked</c> (needs information/credentials only a human has).</summary>
    ReportedBlocked,

    /// <summary>CLI hit the tier's time budget.</summary>
    Timeout,

    /// <summary>Output contract (.ai-run/ artifacts, scope, schema) validation failed.</summary>
    ContractViolation,

    /// <summary>The model reported <c>failed</c> (e.g. its own verification did not pass).</summary>
    ReportedFailed,

    /// <summary>A budget (request/plan/day/month) has no room for the run; a maintainer must approve or raise it (plan 007). Never escalated.</summary>
    BudgetExceeded,

    /// <summary>Secret detection is never a model escalation or retry signal.</summary>
    SecretDetected,
    PolicyViolation,
    ProviderFailure,
    RepairStopped,
}

/// <summary>A run that did not produce an acceptable result. The message is already redacted and safe to store.</summary>
public sealed class WorkRequestExecutionException : Exception
{
    public WorkRequestExecutionException(string message)
        : this(message, RunFailureKind.Other) { }

    public WorkRequestExecutionException(string message, RunFailureKind kind)
        : base(message) => Kind = kind;

    public RunFailureKind Kind { get; }

    /// <summary>Validate/test-style failures are retried once at the next tier (documentation/plans/002, director/model-registry.md).</summary>
    public bool CanEscalate =>
        Kind
            is RunFailureKind.Timeout
                or RunFailureKind.ContractViolation
                or RunFailureKind.ReportedFailed;
}

/// <summary>
/// Runs one WorkRequest end to end with an AI CLI: route -> provision worktree -> render prompt -> run CLI
/// -> validate .ai-run/ output contract -> persist AgentRun. Any contract violation fails the request with a reason.
/// A validate/test-style failure is retried exactly once at the next tier up; past T4 the request fails for a human.
/// </summary>
public sealed partial class CliWorkRequestExecutor
{
    private const int MaxResultJsonChars = 256 * 1024;
    private const int MaxErrorChars = 2000;
    private const string DefaultBaseBranch = "main";

    /// <summary>Exactly one retry at a higher tier (documentation/plans/002 section 3).</summary>
    public const int MaxEscalations = 1;

    private readonly IModelRouter _router;
    private readonly IWorkspaceProvisioner _provisioner;
    private readonly IAiCliRunner _runner;
    private readonly IRunResultValidator _validator;
    private readonly IWorkRepository _repo;
    private readonly ILogger<CliWorkRequestExecutor> _logger;
    private readonly IRoutingDecisionLog? _routingLog;
    private readonly IProjectPolicyProvider? _policies;
    private readonly IBudgetGuard? _budget;
    private readonly IRunCostRecorder? _cost;
    private readonly IContextBuilder? _context;
    private readonly IApprovalService? _approvals;
    private readonly IApprovalPolicy? _approvalPolicy;
    private readonly IPackageReviewer? _reviewer;
    private readonly IWorkspaceGit? _git;
    private readonly IWorkRequestPublisher? _publisher;
    private readonly IReviewedDiffWorkspace? _reviewWorkspaces;
    private readonly IOutputRedactor _redactor;
    private readonly IWorkspaceSecretGuard? _secretGuard;
    private readonly ISecretScanner? _secretScanner;
    private readonly SecretScanOptions _secretOptions;
    private readonly IWorkspaceChangeGuard? _changeGuard;
    private readonly IAgentPrompts _prompts;
    private readonly IProviderResilience? _providerResilience;
    private readonly IRepairLoop? _repair;
    private readonly IRunArtifactCapture? _artifacts;
    private readonly IPromptContextBuilder? _projectContext;
    private readonly IMemorySuggestionService? _memorySuggestions;

    /// <param name="policies">Chính sách hiệu lực theo project (plan 015). Null = không ràng buộc thêm (dựng tay/test cũ).</param>
    /// <param name="budget">Cổng ngân sách (plan 007). Null = không chặn theo ngân sách.</param>
    /// <param name="cost">Ghi usage/chi phí lên AgentRun và phát metrics (plan 007). Null = không ghi.</param>
    /// <param name="contextBuilder">Chèn đoạn mã liên quan từ chỉ mục vào prompt (plan 010). Null = không có ngữ cảnh.</param>
    public CliWorkRequestExecutor(
        IModelRouter router,
        IWorkspaceProvisioner provisioner,
        IAiCliRunner runner,
        IRunResultValidator validator,
        IWorkRepository repo,
        ILogger<CliWorkRequestExecutor> logger,
        IRoutingDecisionLog? routingLog = null,
        IProjectPolicyProvider? policies = null,
        IBudgetGuard? budget = null,
        IRunCostRecorder? cost = null,
        IContextBuilder? contextBuilder = null,
        IApprovalService? approvals = null,
        IApprovalPolicy? approvalPolicy = null,
        IPackageReviewer? reviewer = null,
        IWorkspaceGit? workspaceGit = null,
        IWorkRequestPublisher? publisher = null,
        IReviewedDiffWorkspace? reviewedWorkspaces = null,
        IOutputRedactor? redactor = null,
        IWorkspaceSecretGuard? secretGuard = null,
        ISecretScanner? secretScanner = null,
        Microsoft.Extensions.Options.IOptions<SecretScanOptions>? secretOptions = null,
        IWorkspaceChangeGuard? changeGuard = null,
        IAgentPrompts? prompts = null,
        IProviderResilience? providerResilience = null,
        IRepairLoop? repair = null,
        IRunArtifactCapture? artifacts = null,
        IPromptContextBuilder? projectContext = null,
        IMemorySuggestionService? memorySuggestions = null
    )
    {
        _budget = budget;
        _cost = cost;
        _context = contextBuilder;
        _approvals = approvals;
        _approvalPolicy = approvalPolicy;
        _reviewer = reviewer;
        _git = workspaceGit;
        _publisher = publisher;
        _reviewWorkspaces = reviewedWorkspaces;
        _redactor = redactor ?? new DefaultOutputRedactor();
        _secretGuard = secretGuard;
        _secretScanner = secretScanner;
        _secretOptions = secretOptions?.Value ?? new();
        _changeGuard = changeGuard;
        _prompts = prompts ?? AgentPrompts.Default;
        _providerResilience = providerResilience;
        _repair = repair;
        _artifacts = artifacts;
        _projectContext = projectContext;
        _memorySuggestions = memorySuggestions;
        _router = router;
        _provisioner = provisioner;
        _runner = runner;
        _validator = validator;
        _repo = repo;
        _logger = logger;
        _routingLog = routingLog;
        _policies = policies;
    }

    /// <summary>Returns the summary from a valid, completed result.json; throws <see cref="WorkRequestExecutionException"/> otherwise.</summary>
    public async Task<string> ExecuteAsync(WorkRequest request, string? plan, CancellationToken ct)
    {
        using var providerOperation = _providerResilience?.BeginOperation();
        var mode = WorkRequestModes.Normalize(request.Mode);
        var packageId = $"WR-{request.Id:N}";
        var filesScope = mode == WorkRequestModes.Analyze ? Array.Empty<string>() : new[] { "**" };

        var (policy, loaded) = await LoadProjectPolicyAsync(request, ct);
        var effective = Hrm.Application.Features.Schedules.ScheduleExecutionPolicy.Apply(
            request,
            loaded
        );
        EnsureProjectServices(request, effective);
        plan = await RequireApprovedPlanAsync(request, plan, effective, ct);

        var routingClock = Stopwatch.StartNew();
        var decision = await RouteRequestAsync(request, policy, ct);
        var first = new Attempt(
            request,
            plan,
            mode,
            packageId,
            filesScope,
            decision,
            0,
            routingClock.ElapsedMilliseconds,
            null,
            effective
        );
        return await RunWithEscalationAsync(first, ct);
    }

    // The real file set is unknown before the agent runs, so the router gets no file list
    // (passing "**" would make triage think every file is touched). Sensitive keywords in title/description still apply.
    // Cấu hình project quyết định model/CLI được phép (plan 015); không đọc được cấu hình hoặc chính sách loại hết
    // lựa chọn → request Failed kèm lý do, không chạy lỏng hơn ý định của project.
    private async Task<(
        ProjectRoutingPolicy? Policy,
        EffectiveProjectSettings? Effective
    )> LoadProjectPolicyAsync(WorkRequest request, CancellationToken ct)
    {
        if (_policies is null)
            return (null, null);
        try
        {
            var effective = await _policies.GetEffectiveAsync(request.ProjectId, ct);
            return (effective.ToRoutingPolicy(), effective);
        }
        catch (Exception ex) when (ex is ProjectNotFoundException or ProjectConfigurationException)
        {
            throw new WorkRequestExecutionException(
                Safe($"Project configuration blocked the run: {ex.Message}")
            );
        }
    }

    private async Task<string?> RequireApprovedPlanAsync(
        WorkRequest request,
        string? plan,
        EffectiveProjectSettings? effective,
        CancellationToken ct
    )
    {
        if (effective?.RequireHumanApproval != true)
            return plan;
        var approved = await _approvals!.GetApprovedPlanAsync(request.Id, ct);
        if (approved is null)
        {
            await _approvals.RequestPlanAsync(
                request,
                plan ?? ("Execute request: " + request.Title),
                ct
            );
            throw new ApprovalPausedException();
        }
        return approved;
    }

    private async Task<RoutingDecision> RouteRequestAsync(
        WorkRequest request,
        ProjectRoutingPolicy? policy,
        CancellationToken ct
    )
    {
        try
        {
            return await _router.RouteAsync(
                new RoutingInput(
                    request.Title,
                    request.Description,
                    Array.Empty<string>(),
                    Policy: policy,
                    CostContext: new RoutingCostContext(
                        request.Id,
                        request.TenantId,
                        request.ProjectId
                    )
                ),
                ct
            );
        }
        catch (NoAvailableCliException ex)
        {
            throw new WorkRequestExecutionException(Safe(ex.Message));
        }
        catch (RoutingPolicyException ex)
        {
            throw new WorkRequestExecutionException(
                Safe($"Project policy blocked the run: {ex.Message}")
            );
        }
    }

    /// <summary>Chạy một lượt; lỗi chất lượng được thử lại đúng một lần ở tier cao hơn, hết tier thì thất bại để người xử lý.</summary>
    private async Task<string> RunWithEscalationAsync(Attempt first, CancellationToken ct)
    {
        var decision = first.Decision;
        var routingMs = first.RoutingMs;
        string? previousFailure = null;
        for (var escalation = 0; ; escalation++)
        {
            try
            {
                var attempt = first with
                {
                    Decision = decision,
                    Escalation = escalation,
                    RoutingMs = routingMs,
                    PreviousFailure = previousFailure,
                };
                return _providerResilience is null
                    ? await RunAttemptAsync(attempt, ct)
                    : await _providerResilience.ExecuteAsync(
                        "executor",
                        decision,
                        (actual, token) =>
                        {
                            decision = actual;
                            return RunAttemptAsync(attempt with { Decision = actual }, token);
                        },
                        (wait, token) => ProviderWaitAsync(first.Request.Id, wait, token),
                        ct
                    );
            }
            catch (WorkRequestExecutionException ex) when (ex.CanEscalate)
            {
                decision = NextTierOrThrow(first.Request, ex, decision, escalation);
                previousFailure = ex.Message;
                routingMs = 0;
            }
        }
    }

    private RoutingDecision NextTierOrThrow(
        WorkRequest request,
        WorkRequestExecutionException ex,
        RoutingDecision decision,
        int escalation
    )
    {
        var next = escalation < MaxEscalations ? _router.Escalate(decision) : null;
        if (next is null)
        {
            var why =
                escalation >= MaxEscalations
                    ? $"escalated once to {decision.Tier} and still failed"
                    : $"already at highest tier {decision.Tier}";
            throw new WorkRequestExecutionException(
                Safe($"{ex.Message} ({why}; needs human attention)"),
                ex.Kind
            );
        }

        _logger.LogWarning(
            "WorkRequest {Id}: {Kind} at {From}; retrying once at {To}",
            request.Id,
            ex.Kind,
            decision.Tier,
            next.Tier
        );
        return next;
    }

    private async Task ProviderWaitAsync(
        Guid workRequestId,
        ProviderWait wait,
        CancellationToken ct
    )
    {
        if (wait.RunId is not { } id)
            return;
        // Repository remains tenant-scoped; no raw provider output is persisted in status metadata.
        var run = (await _repo.GetRunsAsync(workRequestId, ct)).Single(r => r.Id == id);
        if (wait.Waiting)
            run.WaitForProvider(wait.RetryAfterUtc);
        else
            run.EndProviderWait();
        await _repo.UpdateRunAsync(run, ct);
    }

    private sealed record Attempt(
        WorkRequest Request,
        string? Plan,
        string Mode,
        string PackageId,
        IReadOnlyList<string> FilesScope,
        RoutingDecision Decision,
        int Escalation,
        long RoutingMs,
        string? PreviousFailure,
        EffectiveProjectSettings? Settings
    );

    private sealed class RunState
    {
        public RunState(AgentRun run, RoutingDecisionLog? log)
        {
            Run = run;
            Log = log;
        }

        public AgentRun Run { get; }
        public RoutingDecisionLog? Log { get; }
        public Stopwatch Clock { get; } = Stopwatch.StartNew();

        // Plan 007: dữ liệu để chốt usage/chi phí và ngân sách khi run kết thúc.
        public AiCliRequest? CliRequest { get; set; }
        public AiCliResult? Cli { get; set; }
        public bool CliInvoked { get; set; }
        public RunUsage? AgentUsage { get; set; }
        public BudgetReservation? Reservation { get; set; }
        public bool CostCaptured { get; set; }
        public bool RepairStarted { get; set; }
    }

    /// <summary>Giữ chỗ ngân sách trước khi tốn công dựng workspace; bất kể kết cục, phần giữ chỗ luôn được chốt hoặc trả lại.</summary>
    private async Task<string> RunAttemptAsync(Attempt a, CancellationToken ct)
    {
        var reservation = await ReserveBudgetAsync(a, ct);
        try
        {
            return await RunAttemptCoreAsync(a, reservation, ct);
        }
        finally
        {
            // Chưa tới bước chốt chi phí (workspace/CLI không khởi động, bị huỷ...): trả lại chỗ đã giữ.
            if (_budget is not null && reservation is { IsClosed: false })
            {
                try
                {
                    await _budget.SettleAsync(reservation, null, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not release budget reservation for WorkRequest {Id}",
                        a.Request.Id
                    );
                }
            }
        }
    }

    private async Task<BudgetReservation?> ReserveBudgetAsync(Attempt a, CancellationToken ct)
    {
        if (_budget is null)
            return null;

        var d = a.Decision;
        BudgetDecision decision;
        try
        {
            decision = await _budget.ReserveAsync(
                new BudgetRunContext(
                    a.Request.TenantId,
                    a.Request.ProjectId,
                    a.Request.Id,
                    null,
                    d.Cli,
                    d.Model,
                    d.Tier
                ),
                ct
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Fail-closed: không kiểm tra được ngân sách thì không chạy.
            _logger.LogError(ex, "Budget check failed for WorkRequest {Id}", a.Request.Id);
            throw new WorkRequestExecutionException(
                Safe($"Budget check could not be completed: {ex.Message}")
            );
        }

        if (!decision.Allowed)
            throw new WorkRequestExecutionException(
                Safe(decision.Block!.Message),
                RunFailureKind.BudgetExceeded
            );

        return decision.Reservation;
    }

    /// <summary>Ghi usage/chi phí lên AgentRun (trước Complete/Fail để cùng một lần lưu) và chốt ngân sách. Không bao giờ ném.</summary>
    private async Task CaptureCostAsync(RunState state, string status)
    {
        if (state.CostCaptured)
            return;
        state.CostCaptured = true;
        RunCostOutcome? outcome = null;
        if (_cost is not null)
        {
            try
            {
                outcome = _cost.Capture(
                    new RunCostCapture(
                        state.Run,
                        state.CliInvoked ? state.CliRequest?.Prompt : null,
                        state.CliInvoked ? state.Cli : null,
                        state.AgentUsage,
                        status,
                        state.Clock.Elapsed
                    )
                );
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not record usage for run {RunId}", state.Run.Id);
            }
        }

        if (_budget is not null && state.Reservation is { IsClosed: false } reservation)
        {
            try
            {
                // Not invoked: release. Invoked but cancelled without usage: settle the configured conservative estimate.
                await _budget.SettleAsync(
                    reservation,
                    state.CliInvoked ? outcome : null,
                    CancellationToken.None
                );
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not settle budget for run {RunId}", state.Run.Id);
            }
        }
    }

    private void EnsureProjectServices(WorkRequest request, EffectiveProjectSettings? settings)
    {
        if (
            request.ScheduleId != null
            && (
                _changeGuard == null
                || _budget == null
                || _cost == null
                || _approvals == null
                || _reviewWorkspaces == null
            )
        )
            throw new WorkRequestExecutionException(
                "Scheduled execution requires guardrails, cost tracking and retained human approval services."
            );
        if (settings is null)
            return;
        if (settings.RequireHumanApproval && _approvals is null)
            throw new WorkRequestExecutionException(
                "Project requires human approval, but the approval service is unavailable."
            );
        if (
            settings.RequireIndependentReview
            && (_reviewer is null || _git is null || _reviewWorkspaces is null)
        )
            throw new WorkRequestExecutionException(
                "Project requires independent review, but reviewer services are unavailable."
            );
        if (settings.OpenPullRequest)
        {
            if (_publisher is null)
                throw new WorkRequestExecutionException(
                    "Project requires PR publishing, but the publisher is unavailable."
                );
            _publisher.ValidateConfiguration(request, settings);
        }
    }

    /// <summary>
    /// Đoạn mã liên quan từ chỉ mục (plan 010) hoặc null. Best-effort: mọi lỗi/thiếu chỉ mục đều thành "không có ngữ cảnh".
    /// Chỉ log độ dài/băm/số đoạn, không log nội dung.
    /// </summary>
    private async Task<string?> BuildCodeContextAsync(
        Attempt a,
        Workspace workspace,
        CancellationToken ct
    )
    {
        if (_context is null)
            return null;

        var request = a.Request;
        var query = new System.Text.StringBuilder()
            .Append(request.Title)
            .Append('\n')
            .Append(request.Description);
        if (!string.IsNullOrWhiteSpace(a.Plan))
            query.Append('\n').Append(SecretRedactor.Truncate(a.Plan, 1500));

        try
        {
            var result = await _context.BuildAsync(
                new ContextRequest(
                    request.TenantId,
                    request.ProjectId,
                    request.RepoUrl ?? string.Empty,
                    string.IsNullOrWhiteSpace(request.Branch) ? DefaultBaseBranch : request.Branch!,
                    a.Decision.Tier,
                    query.ToString(),
                    request.UseCodeContext,
                    WorkTreePath: workspace.Path,
                    Commit: workspace.BaseCommit
                ),
                ct
            );

            _logger.LogInformation(
                "WorkRequest {Id}: code context status={Status} snippets={Snippets} candidates={Candidates} "
                    + "tokens~{Tokens}/{Budget} chars={Chars} hash={Hash} refresh={Refresh}",
                request.Id,
                result.Status,
                result.Snippets.Count,
                result.Candidates,
                result.EstimatedTokens,
                result.BudgetTokens,
                result.Text?.Length ?? 0,
                result.Hash ?? "-",
                result.Refresh ?? "-"
            );
            return result.Text;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                "WorkRequest {Id}: code context failed ({Type}); continuing without context.",
                request.Id,
                ex.GetType().Name
            );
            return null;
        }
    }

    private async Task<WorkRequestExecutionException> FailAsync(
        RunState state,
        RunFailureKind kind,
        string message,
        string? resultJson
    )
    {
        var safe = Safe(message);
        await CaptureCostAsync(
            state,
            kind == RunFailureKind.Timeout ? RunStatusLabels.TimedOut : RunStatusLabels.Failed
        );
        state.Run.Fail(safe, resultJson);
        await _repo.UpdateRunAsync(state.Run, CancellationToken.None);
        await CompleteRoutingLogAsync(state, RoutingOutcome.Failed, kind.ToString());
        return new WorkRequestExecutionException(safe, kind);
    }

    /// <summary>Best-effort: a logging problem (e.g. table not migrated yet) must never block the pipeline.</summary>
    private async Task<RoutingDecisionLog?> BeginRoutingLogAsync(Attempt a, AgentRun run)
    {
        if (_routingLog is null)
            return null;
        try
        {
            var d = a.Decision;
            var t = d.Triage;
            var entry = RoutingDecisionLog.Start(
                a.Request.Id,
                run.Id,
                a.Escalation,
                d.Tier.ToString(),
                d.Source.ToString(),
                d.Cli,
                d.Model,
                d.Reasons,
                a.RoutingMs,
                t?.Complexity,
                t?.Tier.ToString(),
                t?.Risk,
                t?.Confidence,
                tenantId: a.Request.TenantId
            );
            await _routingLog.AddAsync(entry, CancellationToken.None);
            return entry;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not record routing decision for WorkRequest {Id}",
                a.Request.Id
            );
            return null;
        }
    }

    private async Task CompleteRoutingLogAsync(
        RunState state,
        RoutingOutcome outcome,
        string? failureKind
    )
    {
        if (_routingLog is null || state.Log is null)
            return;
        try
        {
            state.Log.Complete(outcome, failureKind, state.Clock.ElapsedMilliseconds);
            await _routingLog.UpdateAsync(state.Log, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not record routing outcome for run {RunId}",
                state.Run.Id
            );
        }
    }

    private static string Safe(string text) =>
        SecretRedactor.Truncate(SecretRedactor.Redact(text), MaxErrorChars);

    private static string Tail(string text)
    {
        text = text.Trim();
        return text.Length <= 500 ? text : text[^500..];
    }

    private async Task<string?> ReadResultJsonAsync(string workspacePath, CancellationToken ct)
    {
        var path = Path.Combine(workspacePath, ".ai-run", "result.json");
        if (!File.Exists(path))
            return null;
        var text = await File.ReadAllTextAsync(path, ct);
        return OutputSanitizer.RedactJson(
            SecretRedactor.Truncate(text, MaxResultJsonChars),
            _redactor
        );
    }
}
