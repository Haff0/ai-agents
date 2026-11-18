using System.Diagnostics;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.WorkRequests.Execution;
using Microsoft.Extensions.Logging;

namespace Hrm.Application.Features.Dispatch;

public enum PackageSchedulerEventKind
{
    Started,
    Finished,
}

public sealed record PackageSchedulerEvent(
    PackageSchedulerEventKind Kind,
    string PackageId,
    PackageOutcome? Outcome
);

/// <param name="BaseBranchFor">Nhánh gốc của worktree lúc package BẮT ĐẦU (nhánh tích hợp khi đã có package được hợp nhất).</param>
/// <param name="AfterAccepted">
/// Chạy tuần tự (một lúc một package) sau khi một package được reviewer chấp nhận và TRƯỚC khi nó được tính là xong:
/// dùng để hợp nhất vào nhánh tích hợp. Trả về outcome cuối (có thể đổi Accepted thành Blocked khi xung đột).
/// Package vẫn giữ scope của nó trong lúc hook chạy nên package phụ thuộc chỉ bắt đầu sau khi đã được hợp nhất.
/// </param>
public sealed record SchedulerRequest(
    Guid RunId,
    string? RepoUrl,
    Func<WorkPackage, string> BaseBranchFor,
    int MaxParallel,
    bool FailFast = false,
    string? WorkspaceNamespace = null,
    ProjectRoutingPolicy? Policy = null,
    PlanRunBudget? Budget = null,
    Func<WorkPackage, PackageOutcome, CancellationToken, Task<PackageOutcome>>? AfterAccepted =
        null,
    Action<PackageSchedulerEvent>? OnEvent = null,
    IReadOnlyDictionary<string, PackageOutcome>? InitialOutcomes = null,
    Func<WorkPackage, CancellationToken, Task<string?>>? PauseGate = null,
    Guid? ProjectId = null,
    Func<WorkPackage, string?>? RepoUrlFor = null
);

/// <param name="Outcomes">Mỗi package đúng một outcome, theo thứ tự topo.</param>
/// <param name="Cancelled">Bị huỷ từ bên ngoài (huỷ hàng loạt).</param>
/// <param name="PeakParallel">Số package chạy đồng thời lớn nhất đã quan sát.</param>
public sealed record SchedulerResult(
    IReadOnlyList<PackageOutcome> Outcomes,
    bool Cancelled,
    TimeSpan Duration,
    int PeakParallel,
    string? PausedReason = null
);

/// <summary>
/// Chạy các package theo DAG: một package chỉ bắt đầu khi mọi <c>DependsOn</c> đã Accepted; tối đa
/// <see cref="SchedulerRequest.MaxParallel"/> package cùng lúc; hai package có files_scope chồng lấn không bao giờ
/// chạy song song. Không ném lỗi của package: mọi lỗi thành <see cref="PackageOutcome"/>.
/// </summary>
public sealed class PackageScheduler
{
    private readonly IPackageExecutor _executor;
    private readonly ILogger<PackageScheduler> _logger;

    public PackageScheduler(IPackageExecutor executor, ILogger<PackageScheduler> logger)
    {
        _executor = executor;
        _logger = logger;
    }

    public async Task<SchedulerResult> RunAsync(
        PackageGraph graph,
        SchedulerRequest request,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(request);
        if (!graph.IsValid)
            throw new ArgumentException(
                "Đồ thị package không hợp lệ: "
                    + string.Join("; ", graph.Issues.Where(i => i.IsError)),
                nameof(graph)
            );

        var clock = Stopwatch.StartNew();
        using var state = new SchedulerState(graph, request, ct);
        while (true)
        {
            if (state.StopReason is null && ct.IsCancellationRequested)
                state.StopReason = "Đã huỷ hàng loạt trước khi package này chạy.";

            ResolvePending(state.Pending, state.Outcomes, state.StopReason, request.Budget);
            if (state.StopReason is null)
                await StartReadyAsync(state, ct).ConfigureAwait(false);
            if (state.Running.Count == 0)
                break;

            await AwaitNextFinishedAsync(state, ct).ConfigureAwait(false);
        }

        // Không còn gì chạy: package còn lại (nếu có) không thể bắt đầu.
        if (state.PausedReason is null)
            ResolvePending(
                state.Pending,
                state.Outcomes,
                state.StopReason ?? "Không thể bắt đầu.",
                request.Budget
            );

        var ordered = graph
            .Packages.Where(p => state.Outcomes.ContainsKey(p.Id))
            .Select(p => state.Outcomes[p.Id])
            .ToList();
        return new SchedulerResult(
            ordered,
            ct.IsCancellationRequested,
            clock.Elapsed,
            state.Peak,
            state.PausedReason
        );
    }

    /// <summary>Trạng thái của một lần chạy DAG: hàng đợi, package đang chạy, kết quả và cổng hợp nhất.</summary>
    private sealed class SchedulerState : IDisposable
    {
        public SchedulerState(PackageGraph graph, SchedulerRequest request, CancellationToken ct)
        {
            Request = request;
            MaxParallel = Math.Clamp(request.MaxParallel, 1, 64);
            Pending = new List<WorkPackage>(graph.Packages);
            Stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Package đã có kết quả bền vững (tiếp tục sau khi khởi động lại) không bao giờ chạy lại.
            foreach (
                var initial in request.InitialOutcomes ?? new Dictionary<string, PackageOutcome>()
            )
                if (graph.Find(initial.Key) is { } known)
                {
                    Outcomes[initial.Key] = initial.Value;
                    Pending.Remove(known);
                }
        }

        public SchedulerRequest Request { get; }
        public int MaxParallel { get; }
        public Dictionary<string, PackageOutcome> Outcomes { get; } = new(StringComparer.Ordinal);
        public List<WorkPackage> Pending { get; }
        public Dictionary<Task<PackageOutcome>, WorkPackage> Running { get; } = new();
        public SemaphoreSlim MergeGate { get; } = new(1, 1);
        public CancellationTokenSource Stop { get; }
        public int Peak { get; set; }
        public string? StopReason { get; set; }
        public string? PausedReason { get; set; }

        public void Dispose()
        {
            Stop.Dispose();
            MergeGate.Dispose();
        }
    }

    private async Task StartReadyAsync(SchedulerState state, CancellationToken ct)
    {
        foreach (var package in state.Pending.ToList())
        {
            if (state.Running.Count >= state.MaxParallel || state.PausedReason is not null)
                break;
            if (!CanStart(package, state))
                continue;
            // Cổng ngân sách: kiểm TRƯỚC khi bắt đầu mỗi package. Package đang chạy được chạy nốt, package còn lại
            // giữ nguyên trạng thái chờ để PlanRun tiếp tục sau khi người quyết định.
            if (
                state.Request.PauseGate is { } gate
                && await gate(package, ct).ConfigureAwait(false) is { } reason
            )
            {
                state.PausedReason = reason;
                break;
            }
            Start(package, state);
        }
    }

    private static bool CanStart(WorkPackage package, SchedulerState state) =>
        !package.DependsOn.Any(d => !state.Outcomes.TryGetValue(d, out var o) || !o.IsAccepted)
        && !state.Running.Values.Any(r => PackageScopes.Overlaps(r.FilesScope, package.FilesScope));

    private void Start(WorkPackage package, SchedulerState state)
    {
        state.Pending.Remove(package);
        var task = RunOneAsync(package, state.Request, state.MergeGate, state.Stop.Token);
        state.Running[task] = package;
        state.Peak = Math.Max(state.Peak, state.Running.Count);
        _logger.LogInformation(
            "Package {Package} bắt đầu ({Running}/{Max} đang chạy)",
            package.Id,
            state.Running.Count,
            state.MaxParallel
        );
        state.Request.OnEvent?.Invoke(
            new PackageSchedulerEvent(PackageSchedulerEventKind.Started, package.Id, null)
        );
    }

    private async Task AwaitNextFinishedAsync(SchedulerState state, CancellationToken ct)
    {
        var finished = await Task.WhenAny(state.Running.Keys).ConfigureAwait(false);
        var done = state.Running[finished];
        state.Running.Remove(finished);
        var outcome = await finished.ConfigureAwait(false);
        state.Outcomes[done.Id] = outcome;
        _logger.LogInformation(
            "Package {Package} kết thúc: {Status} ({Reason})",
            done.Id,
            outcome.Status,
            outcome.Reason ?? "-"
        );
        state.Request.OnEvent?.Invoke(
            new PackageSchedulerEvent(PackageSchedulerEventKind.Finished, done.Id, outcome)
        );

        if (
            !outcome.IsAccepted
            && state.Request.FailFast
            && state.StopReason is null
            && !ct.IsCancellationRequested
        )
        {
            state.StopReason = $"Fail-fast: package '{done.Id}' kết thúc {outcome.Status}.";
            state.Stop.Cancel();
        }
    }

    private static void ResolvePending(
        List<WorkPackage> pending,
        Dictionary<string, PackageOutcome> outcomes,
        string? stopReason,
        PlanRunBudget? budget
    )
    {
        // Thứ tự topo: phụ thuộc luôn được xét trước nên một lượt là đủ để lan truyền Blocked xuống hạ nguồn.
        foreach (var package in pending.ToList())
        {
            var terminal = TerminalFor(package, outcomes, stopReason, budget);
            if (terminal is null)
                continue;
            outcomes[package.Id] = terminal;
            pending.Remove(package);
        }
    }

    private static PackageOutcome? TerminalFor(
        WorkPackage package,
        Dictionary<string, PackageOutcome> outcomes,
        string? stopReason,
        PlanRunBudget? budget
    )
    {
        foreach (var dependency in package.DependsOn)
        {
            if (!outcomes.TryGetValue(dependency, out var o) || o.IsAccepted)
                continue;
            // Huỷ lan xuống hạ nguồn là Cancelled (không phải lỗi của package), còn lỗi/từ chối mới là Blocked.
            return Terminal(
                package,
                o.Status == PackageOutcomeStatus.Cancelled
                    ? PackageOutcomeStatus.Cancelled
                    : PackageOutcomeStatus.Blocked,
                $"Phụ thuộc '{dependency}' kết thúc {o.Status}, package này không thể chạy."
            );
        }

        if (stopReason is not null)
            return Terminal(package, PackageOutcomeStatus.Cancelled, stopReason);
        if (budget is { Exhausted: true })
            return Terminal(
                package,
                PackageOutcomeStatus.Blocked,
                $"Hết ngân sách {budget.Limit} lượt chạy của plan (Dispatch:MaxRuns); cần người quyết định."
            );
        return null;
    }

    private static PackageOutcome Terminal(
        WorkPackage package,
        PackageOutcomeStatus status,
        string reason
    ) => new(package.Id, status, SecretRedactor.Truncate(reason, 500), null, package.Tier, 0, null);

    private async Task<PackageOutcome> RunOneAsync(
        WorkPackage package,
        SchedulerRequest request,
        SemaphoreSlim mergeGate,
        CancellationToken token
    )
    {
        try
        {
            var execution = new PackageExecutionRequest(
                package,
                request.RunId,
                request.RepoUrlFor?.Invoke(package) ?? request.RepoUrl,
                request.BaseBranchFor(package),
                request.WorkspaceNamespace,
                request.Policy,
                request.Budget,
                request.ProjectId
            );
            var outcome = await _executor.ExecuteAsync(execution, token).ConfigureAwait(false);

            if (outcome.Status != PackageOutcomeStatus.Accepted || request.AfterAccepted is null)
                return outcome;

            await mergeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await request.AfterAccepted(package, outcome, token).ConfigureAwait(false);
            }
            finally
            {
                mergeGate.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return Terminal(package, PackageOutcomeStatus.Cancelled, "Bị huỷ khi đang chạy.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Package {Package} gặp lỗi không lường trước", package.Id);
            return Terminal(
                package,
                PackageOutcomeStatus.Failed,
                SecretRedactor.Redact($"Lỗi không lường trước: {ex.GetType().Name}: {ex.Message}")
            );
        }
    }
}
