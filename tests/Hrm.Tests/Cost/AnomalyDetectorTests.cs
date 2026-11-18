using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Cost;

namespace Hrm.Tests.Cost;

/// <summary>Project ổn định: giờ vừa đóng 11:00 ngày 10-30, 14 ngày nền với api 2 USD/giờ và chat 1 USD/giờ.</summary>
internal static class AnomalyTestData
{
    internal static readonly DateTime Now = new(2026, 10, 30, 12, 30, 0, DateTimeKind.Utc);
    internal static readonly DateTime Hour = new(2026, 10, 30, 11, 0, 0, DateTimeKind.Utc);
    internal static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    internal static readonly Guid Project = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    internal static AnomalyHourlyRow Row(
        DateTime hour,
        string source,
        decimal cost,
        int runs = 2,
        int priced = 2
    ) =>
        new()
        {
            HourUtc = hour,
            TriggerSource = source,
            Model = "model-a",
            Tier = "T2",
            Cli = "claude",
            Runs = runs,
            PricedRuns = priced,
            CostUsd = cost,
        };

    internal static AnomalyInput Stable(
        Func<DateTime, string, decimal?>? baseline = null,
        IEnumerable<AnomalyHourlyRow>? current = null
    )
    {
        var rows = new List<AnomalyHourlyRow>();
        for (var back = 1; back <= CostAnomalyOptions.BaselineDays; back++)
        {
            var hour = Hour.AddDays(-back);
            rows.Add(Row(hour, "api", baseline?.Invoke(hour, "api") ?? 2m));
            rows.Add(Row(hour, "chat", baseline?.Invoke(hour, "chat") ?? 1m));
        }
        rows.AddRange(current ?? [Row(Hour, "api", 2m), Row(Hour, "chat", 1m)]);
        return new()
        {
            TenantId = Tenant,
            ProjectId = Project,
            NowUtc = Now,
            Hourly = rows,
            Days = Days(rows),
        };
    }

    internal static List<CostForecastDay> Days(IEnumerable<AnomalyHourlyRow> rows)
    {
        var days = rows.GroupBy(row => row.HourUtc.Date)
            .Select(group => ClosedOrOpen(group.Key, group.ToList()))
            .ToList();
        return days;
    }

    private static CostForecastDay ClosedOrOpen(DateTime day, List<AnomalyHourlyRow> rows)
    {
        var isToday = day == Now.Date;
        return new()
        {
            DayUtc = day,
            Coverage = isToday
                ? CostForecastCoverageState.Partial
                : CostForecastCoverageState.Complete,
            ReadThroughUtc = isToday ? Now.AddMinutes(-5) : day.AddDays(1),
            CompletedUtc = isToday ? Now.AddMinutes(-5) : Now.AddHours(-1),
            Runs = rows.Sum(row => row.Runs),
            PricedRuns = rows.Sum(row => row.PricedRuns),
            CostUsd = rows.Sum(row => row.CostUsd),
        };
    }

    internal static AnomalyInput With(AnomalyInput input, IEnumerable<AnomalyHourlyRow> hourly) =>
        input with
        {
            Hourly = hourly.ToList(),
            Days = Days(hourly),
        };

    internal static AnomalyRunRow Run(Guid workRequest, decimal? cost, int minutesAgo = 10) =>
        new()
        {
            RunId = Guid.NewGuid(),
            WorkRequestId = workRequest,
            Model = "model-a",
            Tier = "T2",
            StartedUtc = Now.AddMinutes(-minutesAgo),
            CostUsd = cost,
        };

    internal static CostAnomalyResult Detect(
        AnomalyInput input,
        CostAnomalyOptions? options = null
    ) => AnomalyDetector.Detect(input, options ?? new());
}

public sealed class AnomalyDetectorTests
{
    [Fact]
    public void Normal_hour_reports_nothing_and_no_skipped_reasons()
    {
        var result = AnomalyTestData.Detect(AnomalyTestData.Stable());

        Assert.Empty(result.Findings);
        Assert.Empty(result.SkippedReasons);
        Assert.Equal(CostAnomalyOptions.AlgorithmVersion, result.Algorithm);
    }

    [Fact]
    public void Five_times_spend_on_one_source_yields_exactly_one_finding_naming_that_source()
    {
        var input = AnomalyTestData.Stable(
            current:
            [
                AnomalyTestData.Row(AnomalyTestData.Hour, "api", 10m),
                AnomalyTestData.Row(AnomalyTestData.Hour, "chat", 1m),
            ]
        );

        var finding = Assert.Single(AnomalyTestData.Detect(input).Findings);

        Assert.Equal(CostAnomalyRules.SourceSpend, finding.Rule);
        Assert.Equal("api", finding.SubjectKey);
        Assert.Equal(AnomalyTestData.Hour, finding.WindowStartUtc);
        Assert.Equal(10m, finding.Observed);
        Assert.Equal(2m, finding.Baseline);
        Assert.Equal(5m, finding.Ratio);
        Assert.Equal(CostAnomalySeverities.Warning, finding.Severity);
        Assert.Contains("model-a", finding.ExplainJson);
        Assert.True(finding.ExplainJson.Length <= CostAnomalyAlert.MaxExplainLength);
    }

    [Fact]
    public void Ten_times_spend_is_critical()
    {
        var input = AnomalyTestData.Stable(
            current: [AnomalyTestData.Row(AnomalyTestData.Hour, "api", 20m)]
        );

        Assert.Equal(
            CostAnomalySeverities.Critical,
            Assert.Single(AnomalyTestData.Detect(input).Findings).Severity
        );
    }

    [Fact]
    public void Small_absolute_spend_never_alerts_even_when_the_ratio_is_large()
    {
        var input = AnomalyTestData.Stable(
            baseline: (_, source) => source == "api" ? 0.1m : 1m,
            current: [AnomalyTestData.Row(AnomalyTestData.Hour, "api", 0.9m)]
        );

        Assert.Empty(AnomalyTestData.Detect(input).Findings);
    }

    [Theory]
    [InlineData(4.99, false)]
    [InlineData(5, true)]
    public void A_source_with_no_history_alerts_only_from_the_new_source_minimum(
        double cost,
        bool alerts
    )
    {
        var input = AnomalyTestData.Stable(
            current:
            [
                AnomalyTestData.Row(AnomalyTestData.Hour, "api", 2m),
                AnomalyTestData.Row(AnomalyTestData.Hour, "plan_run", (decimal)cost),
            ]
        );

        var findings = AnomalyTestData.Detect(input).Findings;

        Assert.Equal(alerts, findings.Any(f => f.SubjectKey == "plan_run"));
        if (alerts)
            Assert.Null(findings.Single().Ratio);
    }

    [Fact]
    public void Noisy_baseline_needs_the_robust_z_score_and_sensitivity_moves_the_bar()
    {
        // Nền xen kẽ 1 và 3: median 2, MAD 1 => 7 USD có z ≈ 3.4, 10 USD có z ≈ 5.4.
        Func<DateTime, string, decimal?> noisy = (hour, source) =>
            source == "api" ? (hour.Day % 2 == 0 ? 1m : 3m) : 1m;
        var seven = AnomalyTestData.Stable(
            noisy,
            [AnomalyTestData.Row(AnomalyTestData.Hour, "api", 7m)]
        );
        var ten = AnomalyTestData.Stable(
            noisy,
            [AnomalyTestData.Row(AnomalyTestData.Hour, "api", 10m)]
        );
        var high = new CostAnomalyOptions { Sensitivity = CostAnomalySensitivities.High };
        var low = new CostAnomalyOptions { Sensitivity = CostAnomalySensitivities.Low };

        Assert.Empty(AnomalyTestData.Detect(seven).Findings);
        Assert.Empty(AnomalyTestData.Detect(ten).Findings);
        Assert.Empty(AnomalyTestData.Detect(seven, high).Findings);
        Assert.Single(AnomalyTestData.Detect(ten, high).Findings);
        Assert.Empty(AnomalyTestData.Detect(ten, low).Findings);
    }

    [Theory]
    [InlineData(9, 0)]
    [InlineData(10, 1)]
    public void Retry_loop_alerts_from_the_threshold_and_names_the_work_request(
        int runs,
        int expected
    )
    {
        var workRequest = Guid.NewGuid();
        var input = AnomalyTestData.Stable() with
        {
            RecentRuns = Enumerable
                .Range(0, runs)
                .Select(_ => AnomalyTestData.Run(workRequest, 0.1m))
                .ToList(),
        };

        var findings = AnomalyTestData.Detect(input).Findings;

        Assert.Equal(expected, findings.Count);
        if (expected == 1)
        {
            Assert.Equal(CostAnomalyRules.RetryLoop, findings[0].Rule);
            Assert.Equal(workRequest.ToString("D"), findings[0].SubjectKey);
            Assert.Equal(AnomalyContext_HourEnd, findings[0].WindowStartUtc);
            Assert.Equal(CostAnomalySeverities.Warning, findings[0].Severity);
        }
    }

    [Fact]
    public void Retry_loop_ignores_runs_outside_the_window_and_spread_over_requests()
    {
        var input = AnomalyTestData.Stable() with
        {
            RecentRuns = Enumerable
                .Range(0, 20)
                .Select(i => AnomalyTestData.Run(Guid.NewGuid(), 0.1m))
                .Concat(
                    Enumerable
                        .Range(0, 12)
                        .Select(_ =>
                            AnomalyTestData.Run(
                                Guid.Parse("cccccccc-0000-0000-0000-000000000003"),
                                0.1m,
                                minutesAgo: 120
                            )
                        )
                )
                .ToList(),
        };

        Assert.Empty(AnomalyTestData.Detect(input).Findings);
    }

    [Fact]
    public void Twenty_runs_of_one_request_are_critical()
    {
        var workRequest = Guid.NewGuid();
        var input = AnomalyTestData.Stable() with
        {
            RecentRuns = Enumerable
                .Range(0, 20)
                .Select(_ => AnomalyTestData.Run(workRequest, null))
                .ToList(),
        };

        Assert.Equal(
            CostAnomalySeverities.Critical,
            Assert.Single(AnomalyTestData.Detect(input).Findings).Severity
        );
    }

    [Fact]
    public void Expensive_run_must_exceed_the_baseline_p99_with_enough_samples()
    {
        var samples = Enumerable
            .Range(1, 40)
            .Select(i => new AnomalyCostSample("model-a", "T2", i / 10m))
            .ToList();
        var expensive = AnomalyTestData.Run(Guid.NewGuid(), 5m);
        var normal = AnomalyTestData.Run(Guid.NewGuid(), 3m);
        var input = AnomalyTestData.Stable() with
        {
            BaselineSamples = samples,
            RecentRuns = [expensive, normal],
        };

        var finding = Assert.Single(AnomalyTestData.Detect(input).Findings);
        var tooFew = AnomalyTestData.Detect(
            input with
            {
                BaselineSamples = samples.Take(29).ToList(),
            }
        );

        Assert.Equal(CostAnomalyRules.ExpensiveRun, finding.Rule);
        Assert.Equal(expensive.RunId.ToString("D"), finding.SubjectKey);
        Assert.Equal(4m, finding.Baseline);
        Assert.Equal(1.25m, finding.Ratio);
        Assert.Empty(tooFew.Findings);
    }

    [Fact]
    public void Expensive_run_below_the_absolute_minimum_or_different_model_is_ignored()
    {
        var samples = Enumerable
            .Range(1, 40)
            .Select(i => new AnomalyCostSample("model-a", "T2", i / 100m))
            .ToList();
        var cheap = AnomalyTestData.Run(Guid.NewGuid(), 0.9m);
        var other = AnomalyTestData.Run(Guid.NewGuid(), 50m) with { Model = "model-b" };
        var input = AnomalyTestData.Stable() with
        {
            BaselineSamples = samples,
            RecentRuns = [cheap, other],
        };

        Assert.Empty(AnomalyTestData.Detect(input).Findings);
    }

    [Fact]
    public void Unpriced_spike_alerts_when_most_runs_lost_their_price_against_a_priced_baseline()
    {
        var input = AnomalyTestData.Stable(
            current: [AnomalyTestData.Row(AnomalyTestData.Hour, "api", 2m, runs: 20, priced: 4)]
        );

        var finding = Assert.Single(AnomalyTestData.Detect(input).Findings);

        Assert.Equal(CostAnomalyRules.UnpricedSpike, finding.Rule);
        Assert.Equal("unpriced", finding.SubjectKey);
        Assert.Equal(0.8m, finding.Observed);
        Assert.Equal(0m, finding.Baseline);
    }

    [Fact]
    public void Few_runs_do_not_count_as_an_unpriced_spike()
    {
        var input = AnomalyTestData.Stable(
            current: [AnomalyTestData.Row(AnomalyTestData.Hour, "api", 2m, runs: 9, priced: 0)]
        );

        Assert.Empty(AnomalyTestData.Detect(input).Findings);
    }

    [Fact]
    public void Triage_taking_most_of_the_hour_alerts_against_a_baseline_without_triage()
    {
        var input = AnomalyTestData.Stable(
            current:
            [
                AnomalyTestData.Row(AnomalyTestData.Hour, "api", 1m),
                AnomalyTestData.Row(AnomalyTestData.Hour, "triage", 4m),
            ]
        );

        var findings = AnomalyTestData.Detect(input).Findings;

        var triage = Assert.Single(findings, f => f.Rule == CostAnomalyRules.TriageShare);
        Assert.Equal(0.8m, triage.Observed);
        Assert.Equal("triage", triage.SubjectKey);
    }

    [Fact]
    public void Project_still_warming_up_skips_rollup_rules_but_keeps_run_rules()
    {
        var workRequest = Guid.NewGuid();
        var input = AnomalyTestData.Stable(
            current: [AnomalyTestData.Row(AnomalyTestData.Hour, "api", 50m)]
        );
        var young = AnomalyTestData.With(
            input,
            input.Hourly.Where(r => r.HourUtc >= AnomalyTestData.Hour.AddDays(-3))
        ) with
        {
            RecentRuns = Enumerable
                .Range(0, 10)
                .Select(_ => AnomalyTestData.Run(workRequest, 0.1m))
                .ToList(),
        };

        var result = AnomalyTestData.Detect(young);

        Assert.Contains(CostAnomalyReasons.WarmingUp, result.SkippedReasons);
        Assert.Equal(CostAnomalyRules.RetryLoop, Assert.Single(result.Findings).Rule);
    }

    [Fact]
    public void Missing_stale_or_unread_coverage_skips_rollup_rules_with_fixed_reasons()
    {
        var spike = AnomalyTestData.Stable(
            current: [AnomalyTestData.Row(AnomalyTestData.Hour, "api", 50m)]
        );
        var missing = spike with
        {
            Days = spike
                .Days.Where(d => d.DayUtc != AnomalyTestData.Hour.AddDays(-5).Date)
                .ToList(),
        };
        var stale = Edit(
            spike,
            AnomalyTestData.Hour.AddDays(-2).Date,
            d => d with { CompletedUtc = AnomalyTestData.Now.AddHours(-49) }
        );
        var unread = Edit(
            spike,
            AnomalyTestData.Now.Date,
            d => d with { ReadThroughUtc = AnomalyTestData.Hour.AddMinutes(30) }
        );

        Assert.Contains(
            CostForecastReasons.CoverageMissing,
            AnomalyTestData.Detect(missing).SkippedReasons
        );
        Assert.Contains(
            CostForecastReasons.CoverageStale,
            AnomalyTestData.Detect(stale).SkippedReasons
        );
        Assert.Contains(
            CostForecastReasons.CoverageIncomplete,
            AnomalyTestData.Detect(unread).SkippedReasons
        );
        Assert.All(
            new[] { missing, stale, unread },
            input => Assert.Empty(AnomalyTestData.Detect(input).Findings)
        );
    }

    [Fact]
    public void Source_limit_and_invalid_rows_skip_rollup_rules()
    {
        var spike = AnomalyTestData.Stable(
            current: [AnomalyTestData.Row(AnomalyTestData.Hour, "api", 50m)]
        );
        var limited = spike with { SourceLimitExceeded = true };
        var invalid = AnomalyTestData.With(
            spike,
            spike.Hourly.Append(AnomalyTestData.Row(AnomalyTestData.Hour.AddMinutes(5), "api", 1m))
        );

        Assert.Contains(
            CostAnomalyReasons.SourceLimit,
            AnomalyTestData.Detect(limited).SkippedReasons
        );
        Assert.Contains(
            CostAnomalyReasons.InvalidSource,
            AnomalyTestData.Detect(invalid).SkippedReasons
        );
    }

    [Fact]
    public void Same_data_in_any_row_order_gives_the_same_ordered_findings()
    {
        var input = AnomalyTestData.Stable(
            current:
            [
                AnomalyTestData.Row(AnomalyTestData.Hour, "api", 10m),
                AnomalyTestData.Row(AnomalyTestData.Hour, "chat", 8m),
            ]
        );
        var shuffled = input with { Hourly = input.Hourly.Reverse().ToList() };

        var first = AnomalyTestData.Detect(input).Findings;
        var second = AnomalyTestData.Detect(shuffled).Findings;

        Assert.Equal(
            first.Select(f => (f.Rule, f.SubjectKey, f.Observed)),
            second.Select(f => (f.Rule, f.SubjectKey, f.Observed))
        );
        Assert.Equal(new[] { "api", "chat" }, first.Select(f => f.SubjectKey));
    }

    [Fact]
    public void Non_utc_clock_is_rejected_and_options_validate_bounds()
    {
        Assert.Throws<ArgumentException>(() =>
            AnomalyTestData.Detect(
                AnomalyTestData.Stable() with
                {
                    NowUtc = DateTime.SpecifyKind(AnomalyTestData.Now, DateTimeKind.Unspecified),
                }
            )
        );
        Assert.Empty(new CostAnomalyOptions { IntervalSeconds = 0 }.Validate());
        Assert.NotEmpty(new CostAnomalyOptions { Enabled = true, IntervalSeconds = 0 }.Validate());
        Assert.NotEmpty(new CostAnomalyOptions { Sensitivity = "Extreme" }.Validate(force: true));
        Assert.NotEmpty(new CostAnomalyOptions { MinHourlyUsd = 0m }.Validate(force: true));
        Assert.NotEmpty(new CostAnomalyOptions { RetryRunThreshold = 1 }.Validate(force: true));
        Assert.Empty(new CostAnomalyOptions().Validate(force: true));
    }

    private static readonly DateTime AnomalyContext_HourEnd = new(
        2026,
        10,
        30,
        12,
        0,
        0,
        DateTimeKind.Utc
    );

    private static AnomalyInput Edit(
        AnomalyInput input,
        DateTime day,
        Func<CostForecastDay, CostForecastDay> change
    ) => input with { Days = input.Days.Select(d => d.DayUtc == day ? change(d) : d).ToList() };
}
