using System.Globalization;
using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Cost;

namespace Hrm.Application.Features.Cost;

/// <summary>Quan sát Budget snapshot, không mutate counter hoặc lease.</summary>
public static class ThresholdEvaluator
{
    private const decimal MaximumSourceMoney = 1_000_000_000_000m;

    public static ThresholdCrossingDecision Evaluate(
        BudgetThresholdSnapshot snapshot,
        IReadOnlyList<int> thresholds,
        DateTime nowUtc
    )
    {
        if (!HasValidSource(snapshot, nowUtc))
            return Skip("invalid_source");
        if (!HasSupportedScope(snapshot.Scope))
            return Skip("unsupported_scope");
        var values = CostPolicy.Normalize(thresholds);
        var reason = FindSkipReason(snapshot, nowUtc);
        if (reason is not null)
            return Skip(reason);
        return FindCrossings(snapshot, values, nowUtc);
    }

    private static bool HasValidSource(BudgetThresholdSnapshot source, DateTime nowUtc) =>
        source.BudgetId != Guid.Empty
        && source.TenantId != Guid.Empty
        && source.ProjectId != Guid.Empty
        && nowUtc.Kind == DateTimeKind.Utc
        && !string.IsNullOrWhiteSpace(source.ScopeKey)
        && source.ScopeKey.Length <= Budget.MaxScopeKeyLength
        && source.SpentUsd >= 0
        && source.ReservedUsd >= 0
        && source.ReservedUntilUtc is not { Kind: not DateTimeKind.Utc };

    private static bool HasSupportedScope(BudgetScope scope) =>
        scope
            is BudgetScope.Day
                or BudgetScope.Month
                or BudgetScope.Plan
                or BudgetScope.ScheduleMonth;

    private static string? FindSkipReason(BudgetThresholdSnapshot source, DateTime nowUtc)
    {
        if (source.LimitUsd is null)
            return "unlimited_usd";
        if (source.LimitUsd.Value <= 0)
            return "non_positive_cap";
        if (!HasValidPeriod(source, nowUtc))
            return "closed_or_invalid_period";
        var amounts = new[] { source.LimitUsd.Value, source.SpentUsd, source.ReservedUsd };
        return amounts.Any(amount =>
            amount >= MaximumSourceMoney || decimal.Round(amount, 6) != amount
        )
            ? "invalid_source"
            : null;
    }

    private static ThresholdCrossingDecision FindCrossings(
        BudgetThresholdSnapshot source,
        int[] thresholds,
        DateTime nowUtc
    )
    {
        var active =
            source.ReservedUntilUtc is { } until && until < nowUtc ? 0m : source.ReservedUsd;
        var total = checked(source.SpentUsd + active);
        var crossed = thresholds
            .Where(percent => total >= checked(source.LimitUsd!.Value * percent / 100m))
            .ToArray();
        return new(crossed, active);
    }

    private static ThresholdCrossingDecision Skip(string reason) =>
        new(Array.Empty<int>(), 0, reason);

    private static bool HasValidPeriod(BudgetThresholdSnapshot source, DateTime nowUtc)
    {
        if (source.Scope == BudgetScope.Plan)
            return source.PeriodStartUtc is null && source.PeriodEndUtc is null;
        if (!TryReadPeriod(source, out var period))
            return false;
        return source.PeriodStartUtc is { Kind: DateTimeKind.Utc }
            && source.PeriodEndUtc is { Kind: DateTimeKind.Utc }
            && source.PeriodStartUtc == period.Start
            && source.PeriodEndUtc == period.End
            && nowUtc >= period.Start
            && nowUtc < period.End;
    }

    private static bool TryReadPeriod(BudgetThresholdSnapshot source, out UtcPeriod period)
    {
        var key = source.ScopeKey;
        if (source.Scope == BudgetScope.ScheduleMonth && !TryReadScheduleMonthKey(key, out key))
        {
            period = default;
            return false;
        }
        return source.Scope == BudgetScope.Day
            ? TryReadDay(key, out period)
            : TryReadMonth(key, out period);
    }

    private static bool TryReadScheduleMonthKey(string key, out string monthKey)
    {
        monthKey = "";
        if (
            key.Length != 40
            || key[32] != '/'
            || !Guid.TryParseExact(key[..32], "N", out var schedule)
            || schedule == Guid.Empty
            || key[..32] != schedule.ToString("N")
        )
            return false;
        monthKey = key[33..];
        return true;
    }

    private static bool TryReadDay(string key, out UtcPeriod period)
    {
        period = default;
        if (
            !DateOnly.TryParseExact(
                key,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date
            )
            || key != date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            || date == DateOnly.MaxValue
        )
            return false;
        var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        period = new(start, start.AddDays(1));
        return true;
    }

    private static bool TryReadMonth(string key, out UtcPeriod period)
    {
        period = default;
        if (
            key.Length != 7
            || !DateOnly.TryParseExact(
                key + "-01",
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date
            )
            || key != date.ToString("yyyy-MM", CultureInfo.InvariantCulture)
            || date.Year == 9999 && date.Month == 12
        )
            return false;
        var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        period = new(start, start.AddMonths(1));
        return true;
    }

    private readonly record struct UtcPeriod(DateTime Start, DateTime End);
}
