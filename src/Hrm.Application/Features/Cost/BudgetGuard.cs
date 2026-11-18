using System.Globalization;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Application.Observability;
using Hrm.Domain.Cost;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Cost;

/// <summary>
/// Cổng ngân sách (plan 007). Với mỗi run: ước tính chi phí theo tier, giữ chỗ nguyên tử trên mọi ngân sách áp dụng
/// (Request luôn có; Plan/Day/Month khi có trần), chặn nếu bất kỳ ngân sách nào hết chỗ, rồi chốt chi phí thực khi xong.
/// Request đã được người có thẩm quyền duyệt thì vượt trần vẫn chạy (vẫn ghi sổ).
/// </summary>
public sealed class BudgetGuard : IBudgetGuard
{
    private readonly IBudgetStore _store;
    private readonly ICostCalculator _calculator;
    private readonly CostOptions _options;
    private readonly IProjectPolicyProvider? _policies;
    private readonly TimeProvider _time;
    private readonly Hrm.Application.Abstractions.IWorkRepository? _requests;
    private readonly ILogger<BudgetGuard>? _logger;
    private readonly Hrm.Application.Abstractions.Reviews.IReviewRoundBudgetReader? _reviews;

    public BudgetGuard(
        IBudgetStore store,
        ICostCalculator calculator,
        IOptions<CostOptions> options,
        IProjectPolicyProvider? policies = null,
        TimeProvider? time = null,
        ILogger<BudgetGuard>? logger = null,
        Hrm.Application.Abstractions.IWorkRepository? requests = null,
        Hrm.Application.Abstractions.Reviews.IReviewRoundBudgetReader? reviews = null
    )
    {
        _store = store;
        _calculator = calculator;
        _options = options.Value;
        _policies = policies;
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _requests = requests;
        _reviews = reviews;
    }

    /// <summary>Thông số của một lần đặt chỗ: ngữ cảnh run, ước tính, mốc thời gian, TTL và kiểu tính phí CLI.</summary>
    private sealed record Reservation(
        BudgetRunContext Context,
        decimal Estimate,
        DateTime Now,
        TimeSpan Ttl,
        CliBilling Billing
    );

    public async Task<BudgetDecision> ReserveAsync(BudgetRunContext context, CancellationToken ct)
    {
        var work = _requests == null ? null : await _requests.GetAsync(context.WorkRequestId, ct);
        if (!_options.Enabled)
        {
            if (work?.ScheduleId != null || context.ReviewRoundId != null)
                throw new InvalidOperationException(
                    "Scheduled execution requires enabled cost tracking."
                );
            return BudgetDecision.AllowedWithoutBudget;
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var estimate = _calculator.EstimateRun(context.Cli, context.Model, context.Tier);
        var billing = _calculator.BillingOf(context.Cli);
        if (
            context.ReviewRoundId is not null
            && billing != CliBilling.Subscription
            && estimate <= 0
        )
            throw new InvalidOperationException(
                "Review execution requires a positive billed-cost estimate."
            );
        var ttl = TimeSpan.FromMinutes(
            Math.Max(
                Math.Max(1, _options.ReservationMinutes),
                Math.Clamp(context.ReservationMinutes ?? 0, 0, 300)
            )
        );
        var targets = await ResolveTargetsAsync(context, now, ct);
        if (work?.ScheduleId is { } scheduleId)
            AddScheduleTargets(targets, work, scheduleId, context);
        if (context.ReviewRoundId is { } reviewId)
            await AddReviewTargetAsync(targets, context, reviewId, ct);
        return await ClaimAllAsync(targets, new(context, estimate, now, ttl, billing), ct);
    }

    /// <summary>Thêm trần theo lần chạy và theo tháng của lịch; snapshot ngân sách thiếu hoặc lệch dự án thì ném lỗi.</summary>
    private static void AddScheduleTargets(
        List<BudgetTarget> targets,
        Hrm.Domain.Tasks.WorkRequest work,
        Guid scheduleId,
        BudgetRunContext context
    )
    {
        if (
            work.TenantId != context.TenantId
            || work.ProjectId != context.ProjectId
            || work.ScheduleBudgetPerRun is not { } perRun
            || work.ScheduleBudgetPerMonth is not { } perMonth
            || work.ScheduleBudgetMonthUtc is not { } month
        )
            throw new InvalidOperationException(
                "Scheduled budget snapshot is missing or mismatched."
            );
        targets.Add(
            new(
                context.TenantId,
                context.ProjectId,
                BudgetScope.ScheduledRequest,
                work.Id.ToString("N"),
                perRun,
                null
            )
        );
        targets.Add(
            new(
                context.TenantId,
                context.ProjectId,
                BudgetScope.ScheduleMonth,
                FormattableString.Invariant($"{scheduleId:N}/{month:yyyy-MM}"),
                perMonth,
                null,
                month,
                month.AddMonths(1)
            )
        );
    }

    private async Task AddReviewTargetAsync(
        List<BudgetTarget> targets,
        BudgetRunContext context,
        Guid reviewId,
        CancellationToken ct
    )
    {
        if (_reviews is null)
            throw new InvalidOperationException("Review budgeting is unavailable.");
        var cap = await _reviews.ReadCapAsync(
            context.TenantId,
            context.ProjectId,
            context.WorkRequestId,
            reviewId,
            ct
        );
        targets.Add(
            new(
                context.TenantId,
                context.ProjectId,
                BudgetScope.ReviewRound,
                reviewId.ToString("N"),
                cap,
                null
            )
        );
    }

    /// <summary>Giữ chỗ lần lượt trên từng ngân sách; có cái nào hết chỗ thì trả các phần đã giữ và chặn.</summary>
    private async Task<BudgetDecision> ClaimAllAsync(
        List<BudgetTarget> targets,
        Reservation r,
        CancellationToken ct
    )
    {
        var claims = new List<BudgetClaim>();
        var bypass = false;
        try
        {
            foreach (var target in targets)
            {
                var snapshot = await _store.TryReserveAsync(
                    target,
                    r.Estimate,
                    r.Now,
                    r.Ttl,
                    bypass
                        && target.Scope
                            is not (
                                BudgetScope.ScheduledRequest
                                or BudgetScope.ScheduleMonth
                                or BudgetScope.ReviewRound
                            ),
                    ct
                );
                if (!snapshot.Reserved)
                {
                    await ReleaseClaimsAsync(claims, r.Now);
                    return Blocked(target, snapshot, r);
                }

                claims.Add(new BudgetClaim(target, r.Estimate));
                // Request đứng đầu: được duyệt ở đó thì mọi trần phía sau chỉ ghi sổ.
                if (target.Scope == BudgetScope.Request && snapshot.Approved)
                    bypass = true;
            }
        }
        catch
        {
            await ReleaseClaimsAsync(claims, r.Now);
            throw;
        }

        return new BudgetDecision(true, new BudgetReservation(claims, r.Estimate, r.Billing), null);
    }

    private BudgetDecision Blocked(BudgetTarget target, BudgetSnapshot snapshot, Reservation r)
    {
        HrmTelemetry.RecordBudgetBlocked(target.Scope.ToString());
        var message =
            $"{BudgetExceededException.Code}: {snapshot.BlockedReason} "
            + (
                target.Scope == BudgetScope.ReviewRound
                    ? "Review round allocation is exhausted; request approval cannot bypass it. A maintainer must handle the remaining feedback."
                    : "A maintainer can approve this request (POST /api/work-requests/{id}/budget-approval) or the budget can be raised."
            );
        _logger?.LogWarning(
            "Run for WorkRequest {WorkRequestId} blocked by {Scope} budget {ScopeKey} (spent {Spent}, in-flight {Reserved}, estimate {Estimate}, limit {Limit}).",
            r.Context.WorkRequestId,
            snapshot.Scope,
            snapshot.ScopeKey,
            snapshot.SpentUsd,
            snapshot.ReservedUsd,
            r.Estimate,
            snapshot.LimitUsd
        );
        return new BudgetDecision(false, null, new BudgetBlock(snapshot, r.Estimate, message));
    }

    public async Task SettleAsync(
        BudgetReservation reservation,
        RunCostOutcome? outcome,
        CancellationToken ct
    )
    {
        if (!reservation.TryClose())
            return;

        var now = _time.GetUtcNow().UtcDateTime;
        if (outcome is null)
        {
            await ReleaseClaimsAsync(reservation.Claims, now);
            return;
        }

        var actual = ActualCost(reservation, outcome);
        foreach (var claim in reservation.Claims)
        {
            try
            {
                await _store.SettleAsync(
                    claim.Target,
                    claim.ReservedUsd,
                    actual,
                    now,
                    CancellationToken.None
                );
            }
            catch (Exception ex)
            {
                // Chi phí đã nằm trên AgentRun (nguồn sự thật); phần giữ chỗ tự hết hạn. Không làm hỏng kết quả run.
                _logger?.LogError(
                    ex,
                    "Could not settle {Scope} budget {ScopeKey}; reservation will expire on its own.",
                    claim.Target.Scope,
                    claim.Target.ScopeKey
                );
            }
        }
    }

    private decimal ActualCost(BudgetReservation reservation, RunCostOutcome outcome)
    {
        if (
            reservation.Billing == CliBilling.Subscription
            || outcome.Basis == CostBasis.Subscription
        )
            return 0m;
        if (outcome.CostUsd is { } cost)
            return cost;
        return
            _options.CountEstimateWhenCostUnknown
            || reservation.Claims.Any(c =>
                c.Target.Scope is BudgetScope.ScheduledRequest or BudgetScope.ReviewRound
            )
            ? reservation.EstimateUsd
            : 0m;
    }

    private async Task ReleaseClaimsAsync(IEnumerable<BudgetClaim> claims, DateTime now)
    {
        foreach (var claim in claims)
        {
            try
            {
                await _store.ReleaseAsync(
                    claim.Target,
                    claim.ReservedUsd,
                    now,
                    CancellationToken.None
                );
            }
            catch (Exception ex)
            {
                _logger?.LogError(
                    ex,
                    "Could not release {Scope} budget {ScopeKey}; reservation will expire on its own.",
                    claim.Target.Scope,
                    claim.Target.ScopeKey
                );
            }
        }
    }

    private async Task<List<BudgetTarget>> ResolveTargetsAsync(
        BudgetRunContext c,
        DateTime now,
        CancellationToken ct
    )
    {
        var limits = _options.Budgets;
        var targets = new List<BudgetTarget>
        {
            // Luôn có: là chỗ ghi chi phí từng request và là điểm neo của việc duyệt vượt ngân sách.
            new(
                c.TenantId,
                c.ProjectId,
                BudgetScope.Request,
                c.WorkRequestId.ToString("N"),
                limits.PerRequestUsd,
                limits.MaxRunsPerRequest
            ),
        };

        if (!string.IsNullOrWhiteSpace(c.PlanId) && limits.PerPlanUsd is not null)
            targets.Add(
                new BudgetTarget(
                    c.TenantId,
                    c.ProjectId,
                    BudgetScope.Plan,
                    c.PlanId!,
                    limits.PerPlanUsd,
                    null
                )
            );

        var today = now.Date;
        if (limits.PerDayUsd is not null || limits.MaxRunsPerDay is not null)
            targets.Add(
                new BudgetTarget(
                    c.TenantId,
                    c.ProjectId,
                    BudgetScope.Day,
                    today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    limits.PerDayUsd,
                    limits.MaxRunsPerDay,
                    today,
                    today.AddDays(1)
                )
            );

        if (await EffectiveMonthlyLimitAsync(c, ct) is { } monthly)
        {
            var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            targets.Add(
                new BudgetTarget(
                    c.TenantId,
                    c.ProjectId,
                    BudgetScope.Month,
                    monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    monthly,
                    null,
                    monthStart,
                    monthStart.AddMonths(1)
                )
            );
        }

        return targets;
    }

    /// <summary>Trần tháng hiệu lực: lấy mức nhỏ hơn giữa trần hệ thống và trần của project.</summary>
    private async Task<decimal?> EffectiveMonthlyLimitAsync(
        BudgetRunContext c,
        CancellationToken ct
    )
    {
        var monthly = _options.Budgets.PerMonthUsd;
        if (_policies is null)
            return monthly;
        var projectCap = (await _policies.GetEffectiveAsync(c.ProjectId, ct)).MonthlyBudgetUsd;
        if (projectCap is { } cap)
            monthly = monthly is { } sys ? Math.Min(sys, cap) : cap;
        return monthly;
    }
}
