using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.WorkRequests.Execution;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Dispatch;

/// <param name="PackagesDirectory">Thư mục cục bộ chứa <c>*.md</c>. Null = đọc <c>Dispatch:PackagesRoot/&lt;plan&gt;</c> từ nhánh gốc của repo.</param>
/// <param name="Approved">
/// Cổng duyệt DAG của người (director/README.md bước 4). false = chỉ kiểm tra và trả về DAG, KHÔNG chạy AI nào.
/// </param>
/// <param name="ReportDirectory">Ghi <c>&lt;plan&gt;.md/.json</c> vào đây khi có giá trị.</param>
public sealed record DispatchRequest(
    string PlanId,
    string? RepoUrl,
    string BaseBranch,
    string? PackagesDirectory = null,
    bool Approved = false,
    string? ReportDirectory = null,
    string? WorkspaceNamespace = null,
    ProjectRoutingPolicy? Policy = null,
    int? MaxParallel = null,
    int? MaxRuns = null,
    bool DryRun = false,
    PlanRunHooks? Hooks = null
);

public enum DispatchStatus
{
    /// <summary>Package/DAG không hợp lệ: không chạy gì.</summary>
    InvalidPlan,

    /// <summary>DAG hợp lệ nhưng người chưa duyệt: không chạy gì.</summary>
    AwaitingApproval,

    /// <summary>Mọi package Accepted và build/test trên nhánh tích hợp đạt.</summary>
    Completed,

    /// <summary>Có package chưa Accepted (Rejected/Failed/Blocked/Cancelled).</summary>
    Incomplete,

    /// <summary>Mọi package Accepted nhưng build/test của nhánh tích hợp không đạt.</summary>
    VerificationFailed,

    Cancelled,
    Previewed,

    /// <summary>Dừng có chủ đích (hết ngân sách...): package còn lại giữ trạng thái chờ để tiếp tục sau.</summary>
    Paused,
}

public sealed record DispatchResult(
    DispatchStatus Status,
    IReadOnlyList<PackageIssue> Issues,
    PackageGraph? Graph,
    DispatchReport? Report,
    string? ReportPath = null,
    string? IntegrationRepoPath = null,
    IReadOnlyList<Hrm.Contracts.WorkRequests.PreviewPackage>? PreviewPackages = null,
    IReadOnlyList<string>? PreviewWarnings = null,
    string? PausedReason = null,
    IReadOnlyList<PackageOutcome>? Outcomes = null
);

/// <summary>
/// Móc để một PlanRun bền vững (plan 055) điều khiển một lượt dispatch: id cố định để mọi AgentRun cùng một WorkRequest neo,
/// kết quả đã có của package (tiếp tục sau khi khởi động lại), cổng ngân sách và luồng sự kiện tiến độ.
/// </summary>
/// <param name="MergedRepoPaths">Package đã hợp nhất vào nhánh tích hợp và repo chứa nhánh đó; nhánh tích hợp không được dựng lại.</param>
/// <param name="RepoUrls">alias -> URL repo cho package có <c>repo_alias</c> (đa repo); alias không có trong đây dùng repo chính.</param>
/// <param name="PauseGate">Trả về lý do dừng (khác null) để không bắt đầu thêm package.</param>
public sealed record PlanRunHooks(
    Guid RunId,
    IReadOnlyDictionary<string, PackageOutcome> InitialOutcomes,
    IReadOnlyDictionary<string, string> MergedRepoPaths,
    Func<WorkPackage, CancellationToken, Task<string?>>? PauseGate = null,
    Action<PackageSchedulerEvent>? OnEvent = null,
    Guid? ProjectId = null,
    IReadOnlyDictionary<string, string>? RepoUrls = null,
    IReadOnlyDictionary<string, string?>? PackageAliases = null
);

/// <summary>
/// Director chạy tự động: đọc package → kiểm DAG → (cổng duyệt) → scheduler chạy song song → hợp nhất từng package đã Accepted
/// vào <c>integration/&lt;plan&gt;</c> → build/test → báo cáo. Không bao giờ ghi vào nhánh gốc (<c>main</c>).
/// </summary>
public sealed class PlanDispatcher
{
    private static readonly Regex PlanRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private readonly DispatchPreviewer _previewer;
    private readonly PackageScheduler _scheduler;
    private readonly IPackageExecutor _executor;
    private readonly IBranchIntegrator _integrator;
    private readonly IWorkspaceProvisioner _provisioner;
    private readonly DispatchOptions _options;
    private readonly ILogger<PlanDispatcher> _logger;
    private readonly TimeProvider _time;
    private readonly Hrm.Application.Abstractions.Cost.IDispatchCostRunner? _costRunner;
    private readonly IDispatchReportStore? _reportStore;

    public PlanDispatcher(
        PackageScheduler scheduler,
        IPackageExecutor executor,
        IBranchIntegrator integrator,
        IWorkspaceProvisioner provisioner,
        IOptions<DispatchOptions> options,
        ILogger<PlanDispatcher> logger,
        TimeProvider? time = null,
        Hrm.Application.Abstractions.Cost.IDispatchCostRunner? costRunner = null,
        Hrm.Application.Features.Preview.CostEstimator? estimator = null,
        Hrm.Application.Abstractions.Preview.IPreviewRouter? previewRouter = null,
        Hrm.Application.Abstractions.Preview.IPreviewBudgetReader? previewBudget = null,
        Hrm.Application.Abstractions.Tenancy.ITenantContext? previewTenant = null,
        IOptions<Hrm.Application.Abstractions.Candidates.CandidatePolicy>? candidates = null,
        IDispatchReportStore? reportStore = null
    )
    {
        _reportStore = reportStore;
        _previewer = new DispatchPreviewer(
            estimator,
            previewRouter,
            previewBudget,
            previewTenant,
            candidates?.Value ?? new()
        );
        _scheduler = scheduler;
        _executor = executor;
        _integrator = integrator;
        _provisioner = provisioner;
        _options = options.Value;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _costRunner = costRunner;
    }

    /// <summary>Trạng thái dùng chung giữa luồng scheduler và hook hợp nhất (chạy tuần tự nhưng trên luồng khác).</summary>
    private sealed class RunState
    {
        private readonly object _gate = new();
        private readonly HashSet<string> _readyAliases = new(StringComparer.Ordinal);
        private readonly HashSet<string> _prepared = new(StringComparer.Ordinal);
        private readonly List<string> _repoPaths = new();

        public RunState(Guid? id = null) => Id = id ?? Guid.NewGuid();

        public Guid Id { get; }

        /// <summary>Nhánh tích hợp của repo này đã được dựng lại cho lần điều phối này (mỗi repo làm một lần).</summary>
        public bool IsPrepared(string repoPath)
        {
            lock (_gate)
                return _prepared.Contains(repoPath);
        }

        public void MarkPrepared(string repoPath)
        {
            lock (_gate)
                _prepared.Add(repoPath);
        }

        /// <summary>Repo (theo alias; null = repo chính) đã có package hợp nhất vào nhánh tích hợp.</summary>
        public bool IsReady(string? alias)
        {
            lock (_gate)
                return _readyAliases.Contains(alias ?? "");
        }

        /// <summary>Mọi repo có package đã hợp nhất, theo thứ tự xuất hiện.</summary>
        public IReadOnlyList<string> RepoPaths
        {
            get
            {
                lock (_gate)
                    return _repoPaths.ToList();
            }
        }

        public string? RepoPath { get; private set; }
        public List<string> Merged { get; } = new();
        public List<string> Conflicts { get; } = new();
        public Dictionary<string, string> MergeStatus { get; } = new(StringComparer.Ordinal);

        public void MarkMerged(string packageId, string repoPath, string? alias = null)
        {
            lock (_gate)
            {
                _readyAliases.Add(alias ?? "");
                if (!_repoPaths.Contains(repoPath))
                    _repoPaths.Add(repoPath);
                RepoPath ??= repoPath;
                Merged.Add(packageId);
                MergeStatus[packageId] = "merged";
            }
        }

        public void MarkConflict(string packageId, string repoPath)
        {
            lock (_gate)
            {
                RepoPath ??= repoPath;
                Conflicts.Add(packageId);
                MergeStatus[packageId] = "conflict";
            }
        }
    }

    /// <summary>Mọi thứ của một lần điều phối đã duyệt: yêu cầu, đồ thị, trạng thái hợp nhất, ngân sách và giới hạn.</summary>
    private sealed record RunPlan(
        DispatchRequest Request,
        PlanLoadResult Load,
        RunState Run,
        PlanRunBudget Budget,
        DateTimeOffset Started,
        int MaxParallel,
        string IntegrationBranch
    );

    /// <summary>Package vừa Accepted nhưng xung đột khi hợp nhất vào nhánh tích hợp.</summary>
    private sealed record MergeConflict(
        WorkPackage Package,
        PackageOutcome Outcome,
        MergeOutcome Merge
    );

    /// <summary>Kết quả build/test của nhánh tích hợp; <c>Passed</c> null = không có gì để kiểm chứng.</summary>
    private readonly record struct BuildVerdict(bool? Passed, string? LogTail);

    public async Task<DispatchResult> RunAsync(DispatchRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ValidateRequest(request) is { } invalid)
            return invalid;

        PlanLoadResult load;
        try
        {
            load = await LoadAsync(request, ct).ConfigureAwait(false);
        }
        catch (WorkspaceException ex)
        {
            return Invalid(
                new PackageIssue(
                    IssueSeverity.Error,
                    PackageIssueCodes.Io,
                    SecretRedactor.Redact($"Không đọc được package từ repo: {ex.Message}")
                )
            );
        }

        if (!load.Ok)
            return new DispatchResult(DispatchStatus.InvalidPlan, load.Issues, load.Graph, null);
        if (request.DryRun)
            return await _previewer.PreviewAsync(request, load, ct).ConfigureAwait(false);
        if (!request.Approved)
        {
            _logger.LogInformation(
                "Plan {Plan}: DAG hợp lệ ({Count} package), chờ người duyệt trước khi chạy.",
                request.PlanId,
                load.Graph.Packages.Count
            );
            return new DispatchResult(
                DispatchStatus.AwaitingApproval,
                load.Issues,
                load.Graph,
                null
            );
        }
        return await RunApprovedAsync(CreateRunPlan(request, load), ct).ConfigureAwait(false);
    }

    private static DispatchResult? ValidateRequest(DispatchRequest request)
    {
        if (request.PlanId is null || !PlanRegex.IsMatch(request.PlanId))
            return InvalidField($"Plan id không hợp lệ: '{request.PlanId}'.");
        if (string.IsNullOrWhiteSpace(request.BaseBranch))
            return InvalidField("Thiếu nhánh gốc.");
        if (request.DryRun && string.IsNullOrWhiteSpace(request.PackagesDirectory))
            return InvalidField(
                "Dry-run requires a local PackagesDirectory; no checkout is created."
            );
        return null;
    }

    private RunPlan CreateRunPlan(DispatchRequest request, PlanLoadResult load)
    {
        var started = _time.GetUtcNow();
        var run = new RunState(request.Hooks?.RunId);
        SeedFromHooks(run, request.Hooks);
        var maxParallel = Math.Clamp(request.MaxParallel ?? _options.EffectiveMaxParallel, 1, 16);
        var maxRuns = Math.Max(0, request.MaxRuns ?? _options.MaxRuns);
        return new RunPlan(
            request,
            load,
            run,
            new PlanRunBudget(maxRuns),
            started,
            maxParallel,
            IntegrationBranchName(request.PlanId)
        );
    }

    private async Task<DispatchResult> RunApprovedAsync(RunPlan plan, CancellationToken ct)
    {
        var run = plan.Run;
        var scheduled = await _scheduler
            .RunAsync(plan.Load.Graph, SchedulerRequestFor(plan), ct)
            .ConfigureAwait(false);

        if (scheduled.PausedReason is not null)
        {
            // Dừng giữa chừng (vd. hết ngân sách): chưa build/test, chưa báo cáo cuối; PlanRun tiếp tục từ package còn chờ.
            foreach (var repoPath in run.RepoPaths)
                await ReleaseIntegrationAsync(plan.Request.PlanId, repoPath).ConfigureAwait(false);
            return new DispatchResult(
                DispatchStatus.Paused,
                plan.Load.Issues,
                plan.Load.Graph,
                null,
                IntegrationRepoPath: run.RepoPath,
                PausedReason: scheduled.PausedReason,
                Outcomes: scheduled.Outcomes
            );
        }

        // Build/test một lần trên đầu nhánh tích hợp (sau khi mọi package đã hợp nhất).
        var verdict = await VerifyIntegrationAsync(plan).ConfigureAwait(false);
        var report = BuildReport(plan, scheduled, verdict);
        if (_costRunner is not null)
            report = report with
            {
                Cost = await _costRunner.CompleteAsync(
                    run.Id,
                    report.Green,
                    CancellationToken.None
                ),
            };

        var reportPath = await WriteReportAsync(report, plan.Request.ReportDirectory)
            .ConfigureAwait(false);
        var status = FinalStatus(scheduled, report, verdict);
        await SaveReportAsync(run.Id, status, report).ConfigureAwait(false);
        return new DispatchResult(
            status,
            plan.Load.Issues,
            plan.Load.Graph,
            report,
            reportPath,
            run.RepoPath,
            Outcomes: scheduled.Outcomes
        );
    }

    private SchedulerRequest SchedulerRequestFor(RunPlan plan)
    {
        var request = plan.Request;
        var run = plan.Run;
        return new SchedulerRequest(
            run.Id,
            request.RepoUrl,
            package => run.IsReady(package.RepoAlias) ? plan.IntegrationBranch : request.BaseBranch,
            plan.MaxParallel,
            _options.FailFast,
            request.WorkspaceNamespace,
            request.Policy,
            plan.Budget,
            (package, outcome, token) => IntegrateAcceptedAsync(package, outcome, plan, token),
            request.Hooks?.OnEvent,
            request.Hooks?.InitialOutcomes,
            request.Hooks?.PauseGate,
            request.Hooks?.ProjectId,
            package => RepoUrlOf(request, package)
        );
    }

    /// <summary>Mỗi repo có nhánh tích hợp riêng nên mỗi repo được build/test riêng; chỉ xanh khi mọi repo xanh.</summary>
    private async Task<BuildVerdict> VerifyIntegrationAsync(RunPlan plan)
    {
        var run = plan.Run;
        if (run.Merged.Count == 0 || run.RepoPaths.Count == 0)
            return default;

        var passed = true;
        string? logTail = null;
        foreach (var repoPath in run.RepoPaths)
        {
            var verdict = await VerifyRepoAsync(plan.Request.PlanId, repoPath)
                .ConfigureAwait(false);
            if (verdict.Passed != true)
            {
                passed = false;
                logTail ??= verdict.LogTail;
            }
        }
        return new BuildVerdict(passed, logTail);
    }

    private async Task<BuildVerdict> VerifyRepoAsync(string planId, string repoPath)
    {
        try
        {
            var verification = await _integrator
                .VerifyAsync(planId, repoPath, CancellationToken.None)
                .ConfigureAwait(false);
            return new BuildVerdict(verification.Passed, verification.LogTail);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new BuildVerdict(
                false,
                SecretRedactor.Redact($"Không chạy được kiểm chứng: {ex.Message}")
            );
        }
        finally
        {
            await ReleaseIntegrationAsync(planId, repoPath).ConfigureAwait(false);
        }
    }

    private async Task ReleaseIntegrationAsync(string planId, string repoPath)
    {
        try
        {
            await _integrator
                .ReleaseAsync(planId, repoPath, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không gỡ được worktree tích hợp của plan {Plan}", planId);
        }
    }

    private async Task<string?> WriteReportAsync(DispatchReport report, string? reportDirectory)
    {
        if (string.IsNullOrWhiteSpace(reportDirectory))
            return null;
        try
        {
            return await DispatchReportWriter
                .WriteAsync(report, reportDirectory, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Không ghi được báo cáo vào {Dir}", reportDirectory);
            return null;
        }
    }

    private static DispatchStatus FinalStatus(
        SchedulerResult scheduled,
        DispatchReport report,
        BuildVerdict verdict
    ) =>
        scheduled.Cancelled ? DispatchStatus.Cancelled
        : !report.AllAccepted ? DispatchStatus.Incomplete
        : verdict.Passed == true ? DispatchStatus.Completed
        : DispatchStatus.VerificationFailed;

    private async Task SaveReportAsync(Guid runId, DispatchStatus status, DispatchReport report)
    {
        if (_reportStore is null)
            return;
        try
        {
            // DAG trên dashboard (plan 009). Việc đã chạy xong: lỗi lưu chỉ cảnh báo, như ghi file báo cáo.
            await _reportStore
                .SaveAsync(runId, status.ToString(), report, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Không lưu được báo cáo dispatch {PlanId} vào DB",
                report.PlanId
            );
        }
    }

    public static string IntegrationBranchName(string planId) => $"integration/{planId}";

    /// <summary>Repo đích của package: alias lạ hoặc không khai báo thì dùng repo chính của lần điều phối.</summary>
    private static string? RepoUrlOf(DispatchRequest request, WorkPackage package) =>
        package.RepoAlias is { } alias
        && request.Hooks?.RepoUrls is { } urls
        && urls.TryGetValue(alias, out var url)
            ? url
            : request.RepoUrl;

    /// <summary>Tiếp tục một PlanRun: nhánh tích hợp đã có các package đã hợp nhất nên không được dựng lại từ nhánh gốc.</summary>
    private static void SeedFromHooks(RunState run, PlanRunHooks? hooks)
    {
        if (hooks is null || hooks.MergedRepoPaths.Count == 0)
            return;
        foreach (var merged in hooks.MergedRepoPaths.OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            run.MarkPrepared(merged.Value);
            run.MarkMerged(
                merged.Key,
                merged.Value,
                hooks.PackageAliases is not null
                && hooks.PackageAliases.TryGetValue(merged.Key, out var alias)
                    ? alias
                    : null
            );
        }
    }

    internal static DispatchResult Invalid(PackageIssue issue) =>
        new(DispatchStatus.InvalidPlan, new[] { issue }, null, null);

    internal static DispatchResult InvalidField(string message) =>
        Invalid(new PackageIssue(IssueSeverity.Error, PackageIssueCodes.InvalidField, message));

    private async Task<PlanLoadResult> LoadAsync(DispatchRequest request, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(request.PackagesDirectory))
            return WorkPackageLoader.LoadDirectory(request.PackagesDirectory, request.PlanId);

        // Package nằm trong repo (director/work-packages/<plan>): đọc từ một worktree tạm của nhánh gốc.
        var branch = $"ai/{request.PlanId}/_load-{Guid.NewGuid().ToString("N")[..8]}";
        var workspace = await _provisioner
            .ProvisionAsync(
                new WorkspaceRequest(
                    Guid.NewGuid(),
                    request.RepoUrl,
                    request.BaseBranch,
                    branch,
                    request.WorkspaceNamespace
                ),
                ct
            )
            .ConfigureAwait(false);
        try
        {
            var root = Path.GetFullPath(workspace.Path);
            var dir = Path.GetFullPath(Path.Combine(root, _options.PackagesRoot, request.PlanId));
            if (
                !dir.StartsWith(
                    root + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase
                )
            )
                throw new WorkspaceException("Dispatch:PackagesRoot trỏ ra ngoài repo.");
            return WorkPackageLoader.LoadDirectory(dir, request.PlanId);
        }
        finally
        {
            try
            {
                await _provisioner
                    .CleanupAsync(workspace, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Dọn worktree đọc package thất bại");
            }
        }
    }

    /// <summary>
    /// Hợp nhất package đã Accepted vào nhánh tích hợp. Xung đột ⇒ (tuỳ chọn) giao role integrator; vẫn không được ⇒ Blocked.
    /// Chạy tuần tự (scheduler giữ cổng), nên nhánh tích hợp không đổi dưới chân lượt chạy integrator.
    /// </summary>
    private async Task<PackageOutcome> IntegrateAcceptedAsync(
        WorkPackage package,
        PackageOutcome outcome,
        RunPlan plan,
        CancellationToken ct
    )
    {
        if (outcome.Branch is null || outcome.RepoPath is null)
            return Blocked(outcome, "Thiếu nhánh/repo của package để hợp nhất vào nhánh tích hợp.");

        var run = plan.Run;
        MergeOutcome merge;
        try
        {
            merge = await MergeIntoIntegrationAsync(
                    plan,
                    outcome.RepoPath,
                    new IntegrationBranch(package.Id, outcome.Branch),
                    ct
                )
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            run.MergeStatus[package.Id] = "not-merged";
            return Blocked(
                outcome,
                SecretRedactor.Redact($"Hợp nhất vào nhánh tích hợp lỗi: {ex.Message}")
            );
        }

        if (merge.Merged)
        {
            run.MarkMerged(package.Id, outcome.RepoPath, package.RepoAlias);
            return outcome;
        }

        run.MarkConflict(package.Id, outcome.RepoPath);
        return await ResolveConflictAsync(new MergeConflict(package, outcome, merge), plan, ct)
            .ConfigureAwait(false);
    }

    private async Task<MergeOutcome> MergeIntoIntegrationAsync(
        RunPlan plan,
        string repoPath,
        IntegrationBranch branch,
        CancellationToken ct
    )
    {
        var request = plan.Request;
        if (!plan.Run.IsPrepared(repoPath))
        {
            await _integrator
                .PrepareAsync(request.PlanId, repoPath, request.BaseBranch, ct)
                .ConfigureAwait(false);
            plan.Run.MarkPrepared(repoPath);
        }

        return await _integrator
            .MergeAsync(request.PlanId, repoPath, request.BaseBranch, branch, ct)
            .ConfigureAwait(false);
    }

    private async Task<PackageOutcome> ResolveConflictAsync(
        MergeConflict conflict,
        RunPlan plan,
        CancellationToken ct
    )
    {
        var merge = conflict.Merge;
        var files =
            merge.ConflictFiles.Count > 0
                ? string.Join(", ", merge.ConflictFiles.Take(10))
                : (merge.Detail ?? "không rõ");
        _logger.LogWarning(
            "Package {Package} xung đột khi hợp nhất vào {Branch}: {Files}",
            conflict.Package.Id,
            merge.IntegrationBranch,
            files
        );

        if (_options.AutoIntegrator && merge.ConflictFiles.Count > 0 && !plan.Budget.Exhausted)
        {
            var resolved = await TryIntegratorAsync(conflict, plan, ct).ConfigureAwait(false);
            if (resolved is not null)
                return resolved;
        }

        return Blocked(
            conflict.Outcome,
            $"Xung đột khi hợp nhất vào {merge.IntegrationBranch} ({files}); cần role integrator."
        );
    }

    private async Task<PackageOutcome?> TryIntegratorAsync(
        MergeConflict conflict,
        RunPlan plan,
        CancellationToken ct
    )
    {
        var package = conflict.Package;
        var integrator = IntegratorPackage(conflict);

        _logger.LogInformation("Giao role integrator giải xung đột của {Package}", package.Id);
        var result = await RunIntegratorAsync(conflict, plan, integrator, ct).ConfigureAwait(false);
        if (!result.IsAccepted || result.Branch is null || result.RepoPath is null)
        {
            _logger.LogWarning(
                "Integrator cho {Package} không thành công: {Status} {Reason}",
                package.Id,
                result.Status,
                result.Reason
            );
            return null;
        }

        var branch = new IntegrationBranch(integrator.Id, result.Branch);
        var merge = await _integrator
            .MergeAsync(plan.Request.PlanId, result.RepoPath, plan.Request.BaseBranch, branch, ct)
            .ConfigureAwait(false);
        if (!merge.Merged)
            return null;

        plan.Run.Conflicts.Remove(package.Id);
        plan.Run.MarkMerged(package.Id, result.RepoPath, package.RepoAlias);
        return conflict.Outcome with
        {
            Reason = $"Đã giải xung đột bằng role integrator ({integrator.Id}, {result.Tier}).",
        };
    }

    private Task<PackageOutcome> RunIntegratorAsync(
        MergeConflict conflict,
        RunPlan plan,
        WorkPackage integrator,
        CancellationToken ct
    )
    {
        var request = plan.Request;
        return _executor.ExecuteAsync(
            new PackageExecutionRequest(
                integrator,
                plan.Run.Id,
                RepoUrlOf(request, conflict.Package),
                conflict.Merge.IntegrationBranch,
                request.WorkspaceNamespace,
                request.Policy,
                plan.Budget
            ),
            ct
        );
    }

    private static WorkPackage IntegratorPackage(MergeConflict conflict)
    {
        var package = conflict.Package;
        var integratorId = $"{package.Id}-INT";
        var scope = package
            .FilesScope.Concat(conflict.Merge.ConflictFiles)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return new WorkPackage(
            integratorId,
            package.PlanId,
            $"Giải xung đột merge {package.Id} vào {conflict.Merge.IntegrationBranch}",
            PackageRoles.Integrator,
            "T3",
            null,
            Array.Empty<string>(),
            scope,
            Array.Empty<string>(),
            $"ai/{package.PlanId}/{integratorId}",
            0,
            IntegratorBody(package, conflict.Outcome.Branch!, conflict.Merge),
            "rule"
        );
    }

    private static string IntegratorBody(WorkPackage package, string branch, MergeOutcome conflict)
    {
        var sb = new StringBuilder();
        AppendIntegratorContext(sb, package, branch, conflict);
        sb.AppendLine("# Việc phải làm");
        sb.AppendLine(
            $"1. Chạy `git merge --no-ff {branch}`; với mỗi file xung đột, đọc cả hai phía rồi sửa sao cho hành vi của cả hai package đều được giữ."
        );
        sb.AppendLine(
            "2. Không còn dấu xung đột (`<<<<<<<`, `=======`, `>>>>>>>`) trong bất kỳ file nào; `git add` rồi hoàn tất commit merge."
        );
        sb.AppendLine(
            "3. Chạy build và test liên quan. Không chắc về ý định của một bên: báo `blocked` kèm lý do, đừng đoán."
        );
        sb.AppendLine();
        sb.AppendLine("# Ràng buộc");
        sb.AppendLine(
            "- Chỉ sửa file thuộc files_scope (gồm file của package gốc và file xung đột); không thêm tính năng mới."
        );
        return sb.ToString();
    }

    private static void AppendIntegratorContext(
        StringBuilder sb,
        WorkPackage package,
        string branch,
        MergeOutcome conflict
    )
    {
        sb.AppendLine("# Mục tiêu");
        sb.AppendLine(
            $"Hợp nhất nhánh `{branch}` (package `{package.Id}`: {package.Title}) vào nhánh hiện tại, giải quyết xung đột và giữ ý định của cả hai bên."
        );
        sb.AppendLine();
        sb.AppendLine("# Bối cảnh");
        sb.AppendLine(
            $"Nhánh hiện tại là nhánh tích hợp `{conflict.IntegrationBranch}` (đã chứa các package khác). Khi hợp nhất tự động, các file sau xung đột:"
        );
        foreach (var file in conflict.ConflictFiles.Take(50))
            sb.AppendLine($"- {file}");
        sb.AppendLine();
    }

    private static PackageOutcome Blocked(PackageOutcome outcome, string reason) =>
        outcome with
        {
            Status = PackageOutcomeStatus.Blocked,
            Reason = SecretRedactor.Truncate(SecretRedactor.Redact(reason), 1000),
        };

    private DispatchReport BuildReport(
        RunPlan plan,
        SchedulerResult scheduled,
        BuildVerdict verdict
    )
    {
        var run = plan.Run;
        var levels = plan
            .Load.Graph.Levels()
            .Select(l => (IReadOnlyList<string>)l.Select(p => p.Id).ToList())
            .ToList();
        return new DispatchReport(
            plan.Request.PlanId,
            plan.Request.BaseBranch,
            plan.Request.RepoUrl,
            plan.Started,
            (_time.GetUtcNow() - plan.Started).TotalSeconds,
            plan.MaxParallel,
            scheduled.PeakParallel,
            plan.Budget.Limit,
            plan.Budget.Used,
            ReportRows(plan, scheduled),
            levels,
            run.Merged.Count > 0 ? plan.IntegrationBranch : null,
            run.Merged.ToList(),
            run.Conflicts.ToList(),
            verdict.Passed,
            verdict.LogTail,
            scheduled.Cancelled
        );
    }

    private static List<PackageReportRow> ReportRows(RunPlan plan, SchedulerResult scheduled)
    {
        var byId = plan.Load.Graph.Packages.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var rows = new List<PackageReportRow>();
        foreach (var outcome in scheduled.Outcomes)
        {
            var mergeStatus =
                plan.Run.MergeStatus.TryGetValue(outcome.PackageId, out var m) ? m
                : outcome.IsAccepted ? "merged"
                : "not-merged";
            rows.Add(ReportRow(byId[outcome.PackageId], outcome, mergeStatus));
        }
        return rows;
    }

    private static PackageReportRow ReportRow(
        WorkPackage package,
        PackageOutcome outcome,
        string mergeStatus
    ) =>
        new(
            package.Id,
            package.Title,
            package.Role,
            outcome.Status.ToString(),
            outcome.Tier ?? package.Tier,
            outcome.Cli,
            outcome.Model,
            outcome.Runs,
            outcome.Escalations,
            outcome.ReviewRounds,
            outcome.Rejections,
            outcome.Duration.TotalSeconds,
            outcome.Branch,
            mergeStatus,
            outcome.Reason,
            package.DependsOn,
            outcome.Result?.Followups ?? Array.Empty<string>(),
            outcome.Findings ?? Array.Empty<ReviewFinding>()
        )
        {
            PolicyViolations = outcome.PolicyViolations,
            Candidates = outcome.Candidates,
        };
}
