using Hrm.Application.Features.Cost;

namespace Hrm.Tests.Cost;

public sealed class CostReportTests
{
    [Theory]
    [InlineData(0.01, true)]
    [InlineData(0.05, false)]
    public void TriageRatioUsesRecordedDollars_AndStrictFivePercentTarget(
        double triageCost,
        bool within
    )
    {
        var now = DateTime.UtcNow;
        var id = Guid.NewGuid();
        var rows = new[]
        {
            new CostRunRow(
                Guid.NewGuid(),
                id,
                Guid.NewGuid(),
                "claude",
                "triage",
                "T0",
                null,
                now,
                "Completed",
                100,
                20,
                (decimal)triageCost,
                "cli",
                "$triage"
            ),
            new CostRunRow(
                Guid.NewGuid(),
                id,
                Guid.NewGuid(),
                "claude",
                "main",
                "T2",
                null,
                now,
                "Completed",
                100,
                20,
                1m,
                "cli",
                "WR-main"
            ),
        };
        var baseline = Hrm.Application.Features.Routing.RoutingReportBuilder.Build(
            Array.Empty<Hrm.Domain.Tasks.RoutingDecisionLog>()
        );
        var report = Hrm.Application.Features.Routing.RoutingReportBuilder.WithUsdCosts(
            baseline,
            rows
        );
        Assert.Equal("usd", report.Triage.CostBasis);
        Assert.True(report.Triage.CostMeasured);
        Assert.Equal(triageCost, report.Triage.CostRatio, 6);
        Assert.Equal(within, report.Triage.CostWithinTarget);
        Assert.Equal(1m, report.Triage.RunCostUsd);
        var unknown = Hrm.Application.Features.Routing.RoutingReportBuilder.WithUsdCosts(
            baseline,
            rows.Select(r => r with { CostUsd = null })
        );
        Assert.False(unknown.Triage.CostMeasured);
        Assert.False(unknown.Triage.CostWithinTarget);
    }

    [Theory]
    [InlineData("model")]
    [InlineData("plan")]
    [InlineData("day")]
    [InlineData("cli")]
    [InlineData("tier")]
    [InlineData("project")]
    public void GroupsPreserveKnownSpendTokensAndUnpricedRunCount(string groupBy)
    {
        var id = Guid.NewGuid();
        var project = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var rows = new[]
        {
            new CostRunRow(
                Guid.NewGuid(),
                id,
                project,
                "claude",
                "a",
                "T1",
                "007",
                now,
                "Completed",
                10,
                5,
                0.1m,
                "cli"
            ),
            new CostRunRow(
                Guid.NewGuid(),
                id,
                project,
                "codex",
                "b",
                "T2",
                null,
                now.AddDays(1),
                "Failed",
                20,
                7,
                0.2m,
                "cli"
            ),
            new CostRunRow(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "claude",
                "a",
                "T1",
                null,
                now,
                "Completed",
                null,
                null,
                null,
                "none"
            ),
        };
        var report = CostReportBuilder.Build(rows, groupBy, now, now.AddDays(2), truncated: true);
        Assert.Equal(0.3m, report.TotalCostUsd);
        Assert.Equal(report.TotalCostUsd, report.Groups.Sum(g => g.CostUsd));
        Assert.Equal(3, report.Runs);
        Assert.Equal(2, report.PricedRuns);
        Assert.Equal(30, report.InputTokens);
        Assert.Equal(12, report.OutputTokens);
        Assert.Equal(report.Runs, report.Groups.Sum(g => g.Runs));
        Assert.True(report.Truncated);
        Assert.Contains("0.300000 USD", CostReportMarkdown.Render(report));
        if (groupBy == "plan")
            Assert.Contains(report.Groups, g => g.Key == $"WR-{id:N}");
    }
}
