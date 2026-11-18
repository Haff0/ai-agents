using System.Diagnostics;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Cost;
using Hrm.Application.Observability;
using Hrm.Domain.Audit;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hrm.Infrastructure.Cost;

/// <summary>Each parallel invocation has its own DI/EF scope. DB/budget failures stop dispatch before CLI execution.</summary>
public sealed class DispatchCostRunner : IDispatchCostRunner
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IAiCliRunner _runner;
    private readonly CostOptions _options;
    private readonly ITenantContext _caller;

    public DispatchCostRunner(
        IServiceScopeFactory scopes,
        IAiCliRunner runner,
        IOptions<CostOptions> options,
        ITenantContext caller
    )
    {
        _scopes = scopes;
        _runner = runner;
        _options = options.Value;
        _caller = caller;
    }

    public async Task<CostReport?> CompleteAsync(
        Guid workRequestId,
        bool completed,
        CancellationToken ct
    )
    {
        if (!_options.Enabled)
            return null;
        using var scope = _scopes.CreateScope();
        var tenant = _caller.TenantId ?? DefaultIds.TenantId;
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(tenant, "dispatch");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = await db.WorkRequests.FirstOrDefaultAsync(w => w.Id == workRequestId, ct);
        if (work is null)
            return null;
        if (work.Status == WorkRequestStatus.Cancelling)
        {
            // CompleteAsync is called after the scheduler has joined every package/candidate.
            work.MarkCancelled();
            await db.SaveChangesAsync(ct);
        }
        else if (work.Status == WorkRequestStatus.Running)
        {
            if (completed)
                work.MarkCompleted("Dispatch completed");
            else
                work.MarkFailed("Dispatch incomplete; inspect the plan report.");
            await db.SaveChangesAsync(ct);
        }
        var from = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var to = DateTime.UtcNow;
        var rows = await scope
            .ServiceProvider.GetRequiredService<ICostReportQueries>()
            .ListRunsAsync(new CostRunFilter(from, to, null, workRequestId, null, 200_000), ct);
        return CostReportBuilder.Build(
            rows.Take(200_000),
            CostGroupBy.Model,
            from,
            to,
            rows.Count > 200_000
        );
    }

    public Task<AiCliResult> RunAsync(
        AiCliRequest request,
        DispatchCostContext context,
        CancellationToken ct
    ) =>
        RunCoreAsync(
            new(request, context, _runner.RunAsync, _runner is not IProviderAwareAiCliRunner),
            ct
        );

    public Task<AiCliResult> RunAsync(
        AiCliRequest request,
        DispatchCostContext context,
        Func<AiCliRequest, CancellationToken, Task<AiCliResult>> execute,
        CancellationToken ct
    ) => RunCoreAsync(new(request, context, execute, StartedByDefault: true), ct);

    /// <summary>Một lần gọi CLI cần hạch toán: yêu cầu, ngữ cảnh chi phí và hàm thực thi thật.</summary>
    private sealed record Invocation(
        AiCliRequest Request,
        DispatchCostContext Context,
        Func<AiCliRequest, CancellationToken, Task<AiCliResult>> Execute,
        bool StartedByDefault
    );

    /// <summary>Danh tính hạch toán của lần gọi: tenant, project của work request và ngữ cảnh review nếu có.</summary>
    private readonly record struct RunScope(
        Guid Tenant,
        Guid Project,
        ReviewExecutionIdentity? Review
    );

    /// <summary>Run đã tạo và dịch vụ trong scope DI dùng để lưu, ghi chi phí và quyết toán ngân sách.</summary>
    private sealed record AccountedRun(
        AgentRun Run,
        AppDbContext Db,
        IBudgetGuard Guard,
        IRunCostRecorder Recorder,
        RunScope Scope,
        BudgetDecision Budget
    );

    /// <summary>Trạng thái đổi trong lúc chạy; đọc lại ở bước quyết toán, kể cả khi bị hủy hoặc lỗi.</summary>
    private sealed class Attempt
    {
        public AiCliResult? Result { get; set; }
        public bool Started { get; set; }
        public bool Cancelled { get; set; }
    }

    private async Task<AiCliResult> RunCoreAsync(Invocation invocation, CancellationToken ct)
    {
        var (request, context, _, _) = invocation;
        using var activity = HrmTelemetry.Activities.StartActivity(
            "hrm.dispatch.cli",
            ActivityKind.Internal
        );
        activity?.SetTag("hrm.cli", request.Cli);
        activity?.SetTag("hrm.tier", context.Tier.ToString());
        var review = ReviewExecutionContext.Current;
        if (
            review is not null
            && (
                review.WorkRequestId != context.WorkRequestId || review.TenantId != _caller.TenantId
            )
        )
            throw new InvalidOperationException("Review accounting identity mismatch.");
        if (!_options.Enabled && review is not null)
            throw new InvalidOperationException("Review execution requires enabled cost tracking.");
        if (!_options.Enabled)
            return await RunUntrackedAsync(invocation, ct);
        using var scope = _scopes.CreateScope();
        using var loggingScope = scope
            .ServiceProvider.GetRequiredService<ILogger<DispatchCostRunner>>()
            .BeginScope(
                new Dictionary<string, object?>
                {
                    ["CorrelationId"] = context.WorkRequestId.ToString("N"),
                    ["TraceId"] = activity?.TraceId.ToString(),
                    ["PlanId"] = context.PlanId,
                }
            );
        var accounted = await BeginAccountedRunAsync(scope, invocation, review, ct);
        return await ExecuteAccountedAsync(accounted, invocation, ct);
    }

    /// <summary>Cost tracking tắt: chỉ chặn lịch chạy định kỳ rồi chạy thẳng, vẫn ghi metric.</summary>
    private async Task<AiCliResult> RunUntrackedAsync(Invocation invocation, CancellationToken ct)
    {
        var (request, context, execute, _) = invocation;
        using var disabledScope = _scopes.CreateScope();
        disabledScope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(_caller.TenantId ?? DefaultIds.TenantId, "dispatch");
        var disabledDb = disabledScope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (
            await disabledDb.WorkRequests.AnyAsync(
                w => w.Id == context.WorkRequestId && w.ScheduleId != null,
                ct
            )
        )
            throw new InvalidOperationException(
                "Scheduled execution requires enabled cost tracking."
            );
        var disabledClock = Stopwatch.StartNew();
        var status = RunStatusLabels.Failed;
        try
        {
            var untracked = await execute(request, ct);
            status =
                untracked.TimedOut ? RunStatusLabels.TimedOut
                : untracked.ExitCode == 0 && untracked.ProviderFailure is null
                    ? RunStatusLabels.Completed
                : RunStatusLabels.Failed;
            return untracked;
        }
        catch (OperationCanceledException)
        {
            status = RunStatusLabels.Cancelled;
            throw;
        }
        finally
        {
            HrmTelemetry.RecordRun(
                status,
                request.Model,
                context.Tier.ToString(),
                disabledClock.Elapsed.TotalSeconds
            );
        }
    }

    /// <summary>Tạo run, đặt trước ngân sách (hoặc lấy phần đã trả trước của candidate) rồi thêm run + audit vào DbContext.</summary>
    private async Task<AccountedRun> BeginAccountedRunAsync(
        IServiceScope scope,
        Invocation invocation,
        ReviewExecutionIdentity? review,
        CancellationToken ct
    )
    {
        var (request, context, _, _) = invocation;
        var tenant = _caller.TenantId ?? DefaultIds.TenantId;
        var project = context.ProjectId ?? DefaultIds.ProjectIdFor(tenant);
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(tenant, "dispatch");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var guard = scope.ServiceProvider.GetRequiredService<IBudgetGuard>();
        var recorder = scope.ServiceProvider.GetRequiredService<IRunCostRecorder>();
        await EnsureAnchorAsync(db, context, tenant, project, ct);
        var captureProject = await db
            .WorkRequests.Where(w => w.Id == context.WorkRequestId)
            .Select(w => w.ProjectId)
            .SingleAsync(ct);
        var candidate = CandidateGroupBudget.Current.Value;
        if (
            candidate is not null
            && (candidate.RequestId != context.WorkRequestId || review is not null)
        )
            throw new InvalidOperationException("Candidate accounting request mismatch.");
        var runScope = new RunScope(tenant, captureProject, review);
        var run = CreateRun(request, context, runScope, candidate);
        var prepaid = candidate?.Take(request.Cli, request.Model, context.Tier);
        var budget = prepaid is not null
            ? new BudgetDecision(true, prepaid, null)
            : await guard.ReserveAsync(BudgetContext(request, context, runScope), ct);
        if (!budget.Allowed)
            throw new BudgetExceededException(budget.Block!);

        db.AgentRuns.Add(run);
        db.AuditEntries.Add(
            AuditEntry.Create(
                tenant,
                DateTime.UtcNow,
                AuditActorTypes.Worker,
                "dispatch",
                "run.started",
                "agentrun",
                run.Id.ToString("D"),
                AuditOutcome.Success,
                context.WorkRequestId.ToString("N")
            )
        );
        return new AccountedRun(run, db, guard, recorder, runScope, budget);
    }

    private static AgentRun CreateRun(
        AiCliRequest request,
        DispatchCostContext context,
        RunScope scope,
        CandidateGroupBudget.Bucket? candidate
    )
    {
        var run = AgentRun.Start(
            context.WorkRequestId,
            request.Cli,
            request.Model,
            context.Tier.ToString(),
            context.PackageId,
            tenantId: scope.Tenant,
            planId: context.PlanId,
            triggerSource: RunTriggerSourceContext.Resolve(
                context.WorkRequestId,
                scope.Tenant,
                context.TriggerSource,
                candidate: candidate is not null,
                review: scope.Review is not null
            )
        );
        run.RecordPromptTemplate(request.PromptTemplateId, request.PromptTemplateVersion);
        if (
            Hrm.Application.Abstractions.MultiRepo.RepoInvocationContext.Current is
            { } repoInvocation
        )
        {
            if (repoInvocation.WorkRequestId != context.WorkRequestId)
                throw new InvalidOperationException("Repository accounting identity mismatch.");
            run.RecordRepository(repoInvocation.Alias);
        }
        if (scope.Review is { } review)
            run.RecordReviewRound(review.RoundId, review.Kind);
        if (candidate is not null)
            run.RecordCandidate(candidate.Id);
        return run;
    }

    private static BudgetRunContext BudgetContext(
        AiCliRequest request,
        DispatchCostContext context,
        RunScope scope
    ) =>
        new(
            scope.Tenant,
            scope.Project,
            context.WorkRequestId,
            context.PlanId,
            request.Cli,
            request.Model,
            context.Tier,
            ReservationMinutes: scope.Review is null ? null : 180,
            ReviewRoundId: scope.Review?.RoundId
        );

    private async Task<AiCliResult> ExecuteAccountedAsync(
        AccountedRun accounted,
        Invocation invocation,
        CancellationToken ct
    )
    {
        var run = accounted.Run;
        var attempt = new Attempt();
        var clock = Stopwatch.StartNew();
        try
        {
            await accounted.Db.SaveChangesAsync(ct);
            attempt.Started = invocation.StartedByDefault;
            var result = await InvokeAsync(accounted, invocation, attempt, ct);
            attempt.Result = result;
            attempt.Started = result.InvocationStarted;
            if (result.ProviderFailure is { } failure)
                run.RecordProviderFailure(failure.Kind.ToString(), failure.RetryAfterUtc);
            if (result.ExitCode == 0 && !result.TimedOut && result.ProviderFailure is null)
                run.Complete(string.Empty);
            else
                run.Fail(
                    result.ProviderFailure?.Message
                        ?? (result.TimedOut ? "CLI timeout" : "CLI failed")
                );
            return result with { AgentRunId = run.Id };
        }
        catch (OperationCanceledException)
        {
            attempt.Cancelled = true;
            run.Fail("Cancelled");
            throw;
        }
        catch
        {
            if (run.Status == AgentRunStatus.Running)
                run.Fail("Dispatch invocation failed");
            throw;
        }
        finally
        {
            await SettleAsync(accounted, invocation, attempt, clock);
        }
    }

    private static async Task<AiCliResult> InvokeAsync(
        AccountedRun accounted,
        Invocation invocation,
        Attempt attempt,
        CancellationToken ct
    )
    {
        var (request, context, execute, _) = invocation;
        try
        {
            return await execute(
                request with
                {
                    CaptureContext = new RunCaptureContext(
                        accounted.Scope.Tenant,
                        accounted.Scope.Project,
                        context.WorkRequestId,
                        accounted.Run.Id
                    ),
                    InvocationStarting = () =>
                    {
                        attempt.Started = true;
                        request.InvocationStarting?.Invoke();
                    },
                },
                ct
            );
        }
        catch (InvalidOperationException)
        {
            attempt.Started = false;
            throw;
        }
    }

    /// <summary>Ghi chi phí và audit kết quả rồi quyết toán/giải phóng phần đặt trước, kể cả khi lưu lỗi.</summary>
    private static async Task SettleAsync(
        AccountedRun accounted,
        Invocation invocation,
        Attempt attempt,
        Stopwatch clock
    )
    {
        var run = accounted.Run;
        var result = attempt.Result;
        var label =
            attempt.Cancelled ? RunStatusLabels.Cancelled
            : result?.TimedOut == true ? RunStatusLabels.TimedOut
            : run.Status == AgentRunStatus.Completed ? RunStatusLabels.Completed
            : RunStatusLabels.Failed;
        var usage = accounted.Recorder.Capture(
            new RunCostCapture(
                run,
                attempt.Started ? invocation.Request.Prompt : null,
                attempt.Started ? result : null,
                null,
                label,
                clock.Elapsed
            )
        );
        accounted.Db.AuditEntries.Add(
            AuditEntry.Create(
                accounted.Scope.Tenant,
                DateTime.UtcNow,
                AuditActorTypes.Worker,
                "dispatch",
                "run." + label,
                "agentrun",
                run.Id.ToString("D"),
                run.Status == AgentRunStatus.Completed ? AuditOutcome.Success : AuditOutcome.Failed,
                invocation.Context.WorkRequestId.ToString("N")
            )
        );
        try
        {
            // Persist usage before settling; even a failed save must release/settle the reservation below.
            await accounted.Db.SaveChangesAsync(CancellationToken.None);
        }
        finally
        {
            if (accounted.Budget.Reservation is { } reservation)
                await accounted.Guard.SettleAsync(
                    reservation,
                    attempt.Started ? usage : null,
                    CancellationToken.None
                );
        }
    }

    public async Task SetProviderWaitAsync(
        Guid workRequestId,
        ProviderWait wait,
        CancellationToken ct
    )
    {
        if (wait.RunId is not { } id)
            return;
        using var scope = _scopes.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(_caller.TenantId ?? DefaultIds.TenantId, "dispatch");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db.AgentRuns.SingleAsync(
            r => r.Id == id && r.WorkRequestId == workRequestId,
            ct
        );
        if (wait.Waiting)
            run.WaitForProvider(wait.RetryAfterUtc);
        else
            run.EndProviderWait();
        await db.SaveChangesAsync(ct);
    }

    public async Task RecordPolicyViolationAsync(
        Guid workRequestId,
        Guid runId,
        string metadata,
        CancellationToken ct
    )
    {
        using var scope = _scopes.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(_caller.TenantId ?? DefaultIds.TenantId, "dispatch");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db.AgentRuns.SingleAsync(
            r => r.Id == runId && r.WorkRequestId == workRequestId,
            ct
        );
        run.RejectByPolicy(metadata);
        await db.SaveChangesAsync(ct);
    }

    internal static async Task EnsureAnchorAsync(
        AppDbContext db,
        DispatchCostContext context,
        Guid tenant,
        Guid project,
        CancellationToken ct
    )
    {
        if (await db.WorkRequests.AnyAsync(w => w.Id == context.WorkRequestId, ct))
            return;
        var anchor = new WorkRequest(
            context.WorkRequestId,
            tenant,
            project,
            $"Dispatch {context.PlanId}",
            "Dispatch usage accounting",
            null,
            null,
            null
        );
        anchor.MarkRunning();
        db.WorkRequests.Add(anchor);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            db.ChangeTracker.Clear();
            // Another parallel package created the same anchor. Other database failures are never swallowed.
            if (!await db.WorkRequests.AnyAsync(w => w.Id == context.WorkRequestId, ct))
                throw;
        }
    }
}
