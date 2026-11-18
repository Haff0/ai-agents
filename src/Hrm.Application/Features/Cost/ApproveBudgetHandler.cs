using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Cost;

/// <summary>
/// Người có thẩm quyền duyệt cho một request bị chặn <c>BudgetExceeded</c> chạy tiếp (plan 007): ghi lần duyệt lên bộ đếm
/// phạm vi Request rồi đưa request về hàng đợi bằng đúng đường retry hiện có (kiểm hạn mức, phát sự kiện qua Outbox).
/// Lần chạy tiếp bỏ qua mọi trần nhưng vẫn ghi sổ chi phí.
/// </summary>
public sealed class ApproveBudgetHandler
{
    private readonly IWorkRepository _repo;
    private readonly IBudgetStore _store;
    private readonly RetryWorkRequestHandler _retry;
    private readonly TimeProvider _time;

    public ApproveBudgetHandler(
        IWorkRepository repo,
        IBudgetStore store,
        RetryWorkRequestHandler retry,
        TimeProvider? time = null
    )
    {
        _repo = repo;
        _store = store;
        _retry = retry;
        _time = time ?? TimeProvider.System;
    }

    public async Task<LifecycleResult> HandleAsync(
        Guid workRequestId,
        string approvedBy,
        string? reason,
        string correlationId,
        CancellationToken ct
    )
    {
        var w = await _repo.GetAsync(workRequestId, ct);
        if (w is null)
            return new LifecycleResult(LifecycleOutcome.NotFound);

        if (w.ScheduleId != null)
            return new LifecycleResult(
                LifecycleOutcome.Conflict,
                workRequestId,
                "Scheduled budget caps cannot be overridden; configure a future schedule run instead."
            );

        if (
            w.Status != WorkRequestStatus.Failed
            || w.Summary is null
            || !w.Summary.StartsWith(BudgetExceededException.Code, StringComparison.Ordinal)
        )
            return new LifecycleResult(
                LifecycleOutcome.Conflict,
                workRequestId,
                $"Only a request blocked by a budget ({BudgetExceededException.Code}) can be approved (current: {w.Status})."
            );

        await _store.ApproveRequestAsync(
            w.TenantId,
            w.ProjectId,
            w.Id,
            approvedBy,
            reason,
            _time.GetUtcNow().UtcDateTime,
            ct
        );

        return await _retry.HandleAsync(workRequestId, RetryMode.Requeue, correlationId, ct);
    }
}
