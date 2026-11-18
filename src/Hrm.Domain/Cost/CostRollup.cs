using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Cost;

public static class CostRollupGranularities
{
    public const string Hour = "hour";
    public const string Day = "day";
}

public readonly record struct CostRollupKey(
    Guid TenantId,
    Guid ProjectId,
    DateTime BucketStartUtc,
    string Granularity,
    string TriggerSource,
    string Model,
    string Tier,
    string Cli
);

/// <summary>Tổng phần chi phí đã biết của một bucket; counts giữ riêng phần chưa định giá.</summary>
public sealed class CostRollup : ITenantScoped
{
    public const int MoneyPrecision = 28;
    public const int MoneyScale = 6;
    public const decimal MaximumCostExclusive = 10000000000000000000000m;

    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public DateTime BucketStartUtc { get; private set; }
    public string Granularity { get; private set; } = "";
    public string TriggerSource { get; private set; } = "";
    public string Model { get; private set; } = "";
    public string Tier { get; private set; } = "";
    public string Cli { get; private set; } = "";
    public int Runs { get; private set; }
    public int PricedRuns { get; private set; }
    public decimal CostUsd { get; private set; }
    public int InputTokenRuns { get; private set; }
    public long? InputTokens { get; private set; }
    public int OutputTokenRuns { get; private set; }
    public long? OutputTokens { get; private set; }
    public int RetryClassifiedRuns { get; private set; }
    public int? RetryRuns { get; private set; }

    private CostRollup() { }

    public static CostRollup Create(
        CostRollupKey key,
        int runs,
        int pricedRuns,
        decimal costUsd,
        int inputTokenRuns,
        long? inputTokens,
        int outputTokenRuns,
        long? outputTokens
    )
    {
        if (key.TenantId == Guid.Empty || key.ProjectId == Guid.Empty)
            throw new ArgumentException(
                "Rollup requires a tenant and project identity.",
                nameof(key)
            );
        if (key.Granularity is not (CostRollupGranularities.Hour or CostRollupGranularities.Day))
            throw new ArgumentException("Invalid rollup granularity.", nameof(key));
        var ticks =
            key.Granularity == CostRollupGranularities.Hour
                ? TimeSpan.TicksPerHour
                : TimeSpan.TicksPerDay;
        if (
            key.BucketStartUtc.Kind != DateTimeKind.Utc
            || key.BucketStartUtc.TimeOfDay.Ticks % ticks != 0
        )
            throw new ArgumentException(
                "Rollup bucket must be aligned to its UTC granularity.",
                nameof(key)
            );
        if (!RunTriggerSources.IsValid(key.TriggerSource))
            throw new ArgumentException("Invalid rollup trigger source.", nameof(key));
        ValidateLabel(key.Model, 128);
        ValidateLabel(key.Tier, 64);
        ValidateLabel(key.Cli, 64);
        if (runs < 1 || pricedRuns < 0 || pricedRuns > runs)
            throw new ArgumentOutOfRangeException(nameof(runs), "Rollup counts are inconsistent.");
        if (
            costUsd < 0
            || costUsd >= MaximumCostExclusive
            || decimal.Round(costUsd, MoneyScale) != costUsd
        )
            throw new ArgumentOutOfRangeException(
                nameof(costUsd),
                "Rollup cost must fit decimal(28,6) without rounding."
            );
        if (pricedRuns == 0 && costUsd != 0)
            throw new ArgumentException(
                "A rollup without priced runs cannot have known spend.",
                nameof(costUsd)
            );
        ValidateTokens(runs, inputTokenRuns, inputTokens);
        ValidateTokens(runs, outputTokenRuns, outputTokens);

        return new()
        {
            TenantId = key.TenantId,
            ProjectId = key.ProjectId,
            BucketStartUtc = key.BucketStartUtc,
            Granularity = key.Granularity,
            TriggerSource = key.TriggerSource,
            Model = key.Model,
            Tier = key.Tier,
            Cli = key.Cli,
            Runs = runs,
            PricedRuns = pricedRuns,
            CostUsd = costUsd,
            InputTokenRuns = inputTokenRuns,
            InputTokens = inputTokens,
            OutputTokenRuns = outputTokenRuns,
            OutputTokens = outputTokens,
            // Chưa có durable marker cho provider retry/non-retry, không biến correction thành retry fact.
            RetryClassifiedRuns = 0,
            RetryRuns = null,
        };
    }

    private static void ValidateLabel(string value, int maximumLength)
    {
        // Giữ nguyên cả label rỗng của ledger cũ, không trim hoặc tự đổi nhóm.
        if (value is null || value.Length > maximumLength)
            throw new ArgumentException("Rollup dimension exceeds its ledger bound.");
    }

    private static void ValidateTokens(int runs, int knownRuns, long? tokens)
    {
        if (knownRuns < 0 || knownRuns > runs || (knownRuns == 0) != (tokens is null) || tokens < 0)
            throw new ArgumentException("Rollup token coverage is inconsistent.");
    }
}
