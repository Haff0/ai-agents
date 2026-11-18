using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;

namespace Hrm.Tests.Cost;

public sealed class CostRollupAggregateTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Project = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly DateTime Day = new(2026, 10, 29, 0, 0, 0, DateTimeKind.Utc);

    private static CostRollupSourceRow Row(
        int hour,
        decimal? usd,
        long? input = 10,
        long? output = 5
    ) =>
        new(
            Guid.NewGuid(),
            Tenant,
            Project,
            Day.AddHours(hour),
            RunTriggerSources.Api,
            "model",
            "T2",
            "cli",
            usd,
            input,
            output
        );

    [Fact]
    public void BothGrainsMatchCostReportWhenEachGrainIsSelectedSeparately()
    {
        var source = new[] { Row(1, 0.4m, 100, 10), Row(1, null, null, null), Row(6, 0.6m, 50, 0) };
        var rollups = CostRollupAggregator.AggregateDay(Tenant, Day, source);
        var report = CostReportBuilder.Build(
            source.Select(x => new CostRunRow(
                x.RunId,
                Guid.NewGuid(),
                x.ProjectId,
                x.Cli,
                x.Model,
                x.Tier,
                null,
                x.StartedUtc,
                "Completed",
                x.InputTokens,
                x.OutputTokens,
                x.CostUsd,
                "cli"
            )),
            CostGroupBy.Day,
            Day,
            Day.AddDays(1)
        );

        foreach (var grain in new[] { CostRollupGranularities.Hour, CostRollupGranularities.Day })
        {
            var selected = rollups.Where(x => x.Granularity == grain).ToArray();
            Assert.Equal(report.Runs, selected.Sum(x => x.Runs));
            Assert.Equal(report.PricedRuns, selected.Sum(x => x.PricedRuns));
            Assert.Equal(report.TotalCostUsd, selected.Sum(x => x.CostUsd));
            Assert.Equal(report.InputTokens, selected.Sum(x => x.InputTokens ?? 0));
            Assert.Equal(report.OutputTokens, selected.Sum(x => x.OutputTokens ?? 0));
        }
        Assert.Single(rollups.Where(x => x.Granularity == CostRollupGranularities.Day));
        Assert.Equal(2, rollups.Count(x => x.Granularity == CostRollupGranularities.Hour));
    }

    [Fact]
    public void UnpricedFactsAndMissingTokensKeepCoverageAndRetryUnknown()
    {
        var source = new[] { Row(2, null, null, null) with { TriggerSource = null } };
        var day = Assert.Single(
            CostRollupAggregator
                .AggregateDay(Tenant, Day, source)
                .Where(x => x.Granularity == CostRollupGranularities.Day)
        );
        Assert.Equal(RunTriggerSources.Unknown, day.TriggerSource);
        Assert.Equal(1, day.Runs);
        Assert.Equal(0, day.PricedRuns);
        Assert.Equal(0m, day.CostUsd);
        Assert.Equal(0, day.InputTokenRuns);
        Assert.Null(day.InputTokens);
        Assert.Equal(0, day.OutputTokenRuns);
        Assert.Null(day.OutputTokens);
        Assert.Equal(0, day.RetryClassifiedRuns);
        Assert.Null(day.RetryRuns);
    }

    [Fact]
    public void ReplayingSameSourceDoesNotMultiplyTotalsAndLateUsageChangesItsOldBucket()
    {
        var original = Row(3, null, null, null);
        var first = CostRollupAggregator.AggregateDay(Tenant, Day, new[] { original });
        var replay = CostRollupAggregator.AggregateDay(Tenant, Day, new[] { original });
        Assert.Equal(first.Select(Snapshot), replay.Select(Snapshot));

        var settled = original with { CostUsd = 0.25m, InputTokens = 100, OutputTokens = 10 };
        var late = CostRollupAggregator.AggregateDay(Tenant, Day, new[] { settled });
        var oldHour = Assert.Single(late.Where(x => x.Granularity == CostRollupGranularities.Hour));
        Assert.Equal(Day.AddHours(3), oldHour.BucketStartUtc);
        Assert.Equal(1, oldHour.Runs);
        Assert.Equal(1, oldHour.PricedRuns);
        Assert.Equal(0.25m, oldHour.CostUsd);
        Assert.Empty(
            CostRollupAggregator.AggregateDay(Tenant, Day, Array.Empty<CostRollupSourceRow>())
        );
    }

    [Fact]
    public void AllDimensionsRemainDistinctAndCorrectionIsNotAProviderRetry()
    {
        var baseline = Row(1, 1m);
        var source = new[]
        {
            baseline,
            baseline with
            {
                RunId = Guid.NewGuid(),
                ProjectId = Guid.NewGuid(),
            },
            baseline with
            {
                RunId = Guid.NewGuid(),
                TriggerSource = RunTriggerSources.Repair,
            },
            baseline with
            {
                RunId = Guid.NewGuid(),
                Model = "Model",
            },
            baseline with
            {
                RunId = Guid.NewGuid(),
                Tier = "T3",
            },
            baseline with
            {
                RunId = Guid.NewGuid(),
                Cli = "other-cli",
            },
        };
        var rows = CostRollupAggregator.AggregateDay(Tenant, Day, source);
        Assert.Equal(source.Length * 2, rows.Count);
        Assert.All(
            rows,
            x =>
            {
                Assert.Null(x.RetryRuns);
                Assert.Equal(0, x.RetryClassifiedRuns);
            }
        );
    }

    [Fact]
    public void AggregateMoneyFitsBeyondSingleLedgerPrecisionWithoutRounding()
    {
        var rows = CostRollupAggregator.AggregateDay(
            Tenant,
            Day,
            new[] { Row(1, 999999999999.999999m), Row(1, 999999999999.999999m) }
        );
        var day = Assert.Single(rows.Where(x => x.Granularity == CostRollupGranularities.Day));
        Assert.Equal(1999999999999.999998m, day.CostUsd);
    }

    [Fact]
    public void TokenOverflowAndSourcePrecisionErrorsDoNotProducePartialResults()
    {
        Assert.Throws<OverflowException>(() =>
            CostRollupAggregator.AggregateDay(
                Tenant,
                Day,
                new[] { Row(1, 0m, long.MaxValue), Row(1, 0m, 1) }
            )
        );
        Assert.Throws<ArgumentException>(() =>
            CostRollupAggregator.AggregateDay(Tenant, Day, new[] { Row(1, 0.0000001m) })
        );
        Assert.Throws<ArgumentException>(() =>
            CostRollupAggregator.AggregateDay(Tenant, Day, new[] { Row(1, -1m) })
        );
    }

    [Fact]
    public void CrossTenantDuplicateAndOutOfWindowFactsAreRejectedRatherThanDropped()
    {
        var row = Row(1, 0.1m);
        Assert.Throws<ArgumentException>(() =>
            CostRollupAggregator.AggregateDay(
                Tenant,
                Day,
                new[] { row with { TenantId = Guid.NewGuid() } }
            )
        );
        Assert.Throws<ArgumentException>(() =>
            CostRollupAggregator.AggregateDay(Tenant, Day, new[] { row, row })
        );
        Assert.Throws<ArgumentException>(() =>
            CostRollupAggregator.AggregateDay(
                Tenant,
                Day,
                new[] { row with { StartedUtc = Day.AddDays(1) } }
            )
        );
        Assert.Throws<ArgumentException>(() =>
            CostRollupAggregator.AggregateDay(
                Tenant,
                DateTime.SpecifyKind(Day, DateTimeKind.Local),
                new[] { row }
            )
        );
        Assert.Throws<CostRollupLimitExceededException>(() =>
            CostRollupAggregator.AggregateDay(
                Tenant,
                Day,
                new[] { row, row with { RunId = Guid.NewGuid() } },
                maximumRows: 1
            )
        );
    }

    private static object Snapshot(CostRollup x) =>
        new
        {
            x.TenantId,
            x.ProjectId,
            x.BucketStartUtc,
            x.Granularity,
            x.TriggerSource,
            x.Model,
            x.Tier,
            x.Cli,
            x.Runs,
            x.PricedRuns,
            x.CostUsd,
            x.InputTokenRuns,
            x.InputTokens,
            x.OutputTokenRuns,
            x.OutputTokens,
            x.RetryClassifiedRuns,
            x.RetryRuns,
        };
}
