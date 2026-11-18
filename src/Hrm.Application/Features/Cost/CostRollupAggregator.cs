using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Cost;

/// <summary>Tính lại một ngày từ facts đã giới hạn; không đọc DB, không tự suy tiền hoặc provider retry.</summary>
public static class CostRollupAggregator
{
    public static IReadOnlyList<CostRollup> AggregateDay(
        Guid tenantId,
        DateTime dayUtc,
        IReadOnlyList<CostRollupSourceRow> source,
        int maximumRows = CostRollupOptions.DefaultMaxRunsPerDay
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        if (
            tenantId == Guid.Empty
            || dayUtc.Kind != DateTimeKind.Utc
            || dayUtc.TimeOfDay != TimeSpan.Zero
            || dayUtc.Date == DateTime.MaxValue.Date
        )
            throw new ArgumentException("Rollup requires a tenant and a canonical UTC day.");
        if (maximumRows is < 1 or > CostRollupOptions.AbsoluteMaxRunsPerDay)
            throw new ArgumentOutOfRangeException(nameof(maximumRows));
        if (source.Count > maximumRows)
            throw new CostRollupLimitExceededException(maximumRows);

        ValidateSource(tenantId, dayUtc, source);

        return source
            .SelectMany(row => BucketKeys(row, dayUtc).Select(key => (Key: key, Row: row)))
            .GroupBy(x => x.Key)
            .Select(group => Sum(group.Key, group.Select(x => x.Row)))
            .OrderBy(x => x.BucketStartUtc)
            .ThenBy(x => x.Granularity, StringComparer.Ordinal)
            .ThenBy(x => x.ProjectId)
            .ThenBy(x => x.TriggerSource, StringComparer.Ordinal)
            .ThenBy(x => x.Model, StringComparer.Ordinal)
            .ThenBy(x => x.Tier, StringComparer.Ordinal)
            .ThenBy(x => x.Cli, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Mọi fact phải thuộc đúng tenant, không trùng run, nằm trong ngày và có số liệu hợp lệ.</summary>
    private static void ValidateSource(
        Guid tenantId,
        DateTime dayUtc,
        IReadOnlyList<CostRollupSourceRow> source
    )
    {
        var ids = new HashSet<Guid>();
        foreach (var row in source)
        {
            if (row.TenantId != tenantId || row.ProjectId == Guid.Empty || row.RunId == Guid.Empty)
                throw new ArgumentException(
                    "Source fact does not match its tenant/project identity.",
                    nameof(source)
                );
            if (!ids.Add(row.RunId))
                throw new ArgumentException(
                    "Duplicate source invocation would double-count rollup spend.",
                    nameof(source)
                );
            if (
                row.StartedUtc.Kind != DateTimeKind.Utc
                || row.StartedUtc < dayUtc
                || row.StartedUtc >= dayUtc.AddDays(1)
            )
                throw new ArgumentException(
                    "Source fact falls outside the canonical UTC day.",
                    nameof(source)
                );
            if (row.TriggerSource is not null && !RunTriggerSources.IsValid(row.TriggerSource))
                throw new ArgumentException(
                    "Source fact contains an invalid trigger source.",
                    nameof(source)
                );
            if (row.InputTokens < 0 || row.OutputTokens < 0)
                throw new ArgumentException(
                    "Source token counts cannot be negative.",
                    nameof(source)
                );
            if (
                row.CostUsd is { } cost
                && (cost < 0 || cost >= 1_000_000_000_000m || decimal.Round(cost, 6) != cost)
            )
                throw new ArgumentException(
                    "Source cost does not fit its ledger decimal(18,6) contract.",
                    nameof(source)
                );
        }
    }

    /// <summary>Mỗi fact đóng góp vào hai bucket: cả ngày và giờ chứa nó.</summary>
    private static CostRollupKey[] BucketKeys(CostRollupSourceRow row, DateTime dayUtc)
    {
        var started = row.StartedUtc;
        var hour = new DateTime(
            started.Year,
            started.Month,
            started.Day,
            started.Hour,
            0,
            0,
            DateTimeKind.Utc
        );
        return
        [
            Key(row, dayUtc, CostRollupGranularities.Day),
            Key(row, hour, CostRollupGranularities.Hour),
        ];
    }

    /// <summary>Cộng dồn các fact của một bucket; token để null khi không fact nào báo (không suy ra 0).</summary>
    private static CostRollup Sum(CostRollupKey key, IEnumerable<CostRollupSourceRow> rows)
    {
        var runs = 0;
        var priced = 0;
        var inputRuns = 0;
        var outputRuns = 0;
        long input = 0;
        long output = 0;
        decimal usd = 0;
        foreach (var row in rows)
        {
            runs++;
            if (row.CostUsd is { } cost)
            {
                priced++;
                usd = checked(usd + cost);
            }
            if (row.InputTokens is { } knownInput)
            {
                inputRuns++;
                input = checked(input + knownInput);
            }
            if (row.OutputTokens is { } knownOutput)
            {
                outputRuns++;
                output = checked(output + knownOutput);
            }
        }
        return CostRollup.Create(
            key,
            runs,
            priced,
            usd,
            inputRuns,
            inputRuns == 0 ? null : input,
            outputRuns,
            outputRuns == 0 ? null : output
        );
    }

    private static CostRollupKey Key(
        CostRollupSourceRow row,
        DateTime bucket,
        string granularity
    ) =>
        new(
            row.TenantId,
            row.ProjectId,
            bucket,
            granularity,
            row.TriggerSource ?? RunTriggerSources.Unknown,
            row.Model,
            row.Tier,
            row.Cli
        );
}
