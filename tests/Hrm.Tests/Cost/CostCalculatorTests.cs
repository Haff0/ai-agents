using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Cost;

public class CostCalculatorTests
{
    internal sealed class ListLogger : ILogger<CostCalculator>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Entries.Add((logLevel, formatter(state, exception)));
    }

    private static CostCalculator Calculator(
        Action<PricingOptions>? pricing = null,
        Action<CostOptions>? cost = null,
        ListLogger? logger = null,
        TimeProvider? time = null
    )
    {
        var p = new PricingOptions();
        pricing?.Invoke(p);
        var c = new CostOptions();
        cost?.Invoke(c);
        return new CostCalculator(Options.Create(p), Options.Create(c), logger, time);
    }

    [Fact]
    public void PricedModel_ComputesFromPerMillionRates()
    {
        // claude-sonnet-5-5: 2 USD vao / 10 USD ra moi 1M token.
        var result = Calculator().Calculate("claude", "claude-sonnet-5-5", 100_000, 10_000);

        Assert.Equal(CostBasis.Priced, result.Basis);
        Assert.Equal(0.3m, result.CostUsd);
    }

    [Fact]
    public void Rounds_ToSixDecimals_HalfUp()
    {
        // 1 token vao x 0.10/1M = 0.0000001 -> 0.000000 ; 5 token = 0.0000005 -> 0.000001 (nua lam tron len).
        var calc = Calculator();

        Assert.Equal(0.000000m, calc.Calculate("claude", "claude-haiku-5-5", 1, 0).CostUsd);
        Assert.Equal(0.000001m, calc.Calculate("claude", "claude-haiku-5-5", 5, 0).CostUsd);
        Assert.Equal(0.000003m, calc.Calculate("claude", "claude-haiku-5-5", 0, 6).CostUsd);
    }

    [Fact]
    public void UnknownModel_YieldsNullAndWarnsOnlyOnce()
    {
        var logger = new ListLogger();
        var calc = Calculator(logger: logger);

        var first = calc.Calculate("claude", "mystery-model-9", 1000, 1000);
        var second = calc.Calculate("claude", "mystery-model-9", 1000, 1000);

        Assert.Null(first.CostUsd);
        Assert.Equal(CostBasis.UnknownModel, first.Basis);
        Assert.Contains("mystery-model-9", first.Note);
        Assert.Null(second.CostUsd);
        var warnings = logger
            .Entries.Where(e =>
                e.Level == LogLevel.Warning && e.Message.Contains("mystery-model-9")
            )
            .ToList();
        Assert.Single(warnings);
    }

    [Theory]
    [InlineData("claude-sonnet-5-5-20261001")]
    [InlineData("CLAUDE-SONNET-5-5")]
    public void DatedOrDifferentlyCasedModelNames_MatchTheBasePrice(string model)
    {
        var result = Calculator().Calculate("claude", model, 1_000_000, 0);

        Assert.Equal(2.0m, result.CostUsd);
    }

    [Fact]
    public void PrefixMatch_RequiresDashBoundary()
    {
        // "claude-sonnet-5-55" khong phai ban dated cua "claude-sonnet-5-5".
        Assert.Null(Calculator().Calculate("claude", "claude-sonnet-5-55", 1000, 1000).CostUsd);
    }

    [Fact]
    public void ConfigurationOverridesAndExtendsTheTable()
    {
        var calc = Calculator(p =>
            p.Models["gemini-2.5-pro"] = new ModelPrice { InputPer1M = 1.25m, OutputPer1M = 10m }
        );

        Assert.Equal(1.25m, calc.Calculate("gemini", "gemini-2.5-pro", 1_000_000, 0).CostUsd);
        Assert.True(calc.IsPriced("gemini-2.5-pro"));
        Assert.False(calc.IsPriced("nope"));
    }

    [Fact]
    public void SubscriptionCli_HasNoTokenCost_ButIsDistinctFromUnknown()
    {
        var calc = Calculator(p => p.Billing["claude"] = CliBilling.Subscription);

        var result = calc.Calculate("claude", "claude-sonnet-5-5", 5000, 500);

        Assert.Null(result.CostUsd);
        Assert.Equal(CostBasis.Subscription, result.Basis);
        Assert.Equal(CliBilling.Subscription, calc.BillingOf("claude"));
        Assert.Equal(CliBilling.PerToken, calc.BillingOf("codex"));
        Assert.Equal(0m, calc.EstimateRun("claude", "claude-sonnet-5-5", ModelTier.T3));
    }

    [Fact]
    public void NoTokens_IsNoUsage()
    {
        var result = Calculator().Calculate("claude", "claude-sonnet-5-5", null, null);

        Assert.Null(result.CostUsd);
        Assert.Equal(CostBasis.NoUsage, result.Basis);
    }

    [Fact]
    public void EstimateRun_UsesTierTokenMixTimesModelPrice()
    {
        var calc = Calculator();

        // T2: 100k vao + 10k ra voi sonnet-5-5 (2/10) = 0.2 + 0.1.
        Assert.Equal(0.3m, calc.EstimateRun("claude", "claude-sonnet-5-5", ModelTier.T2));
        // T3 voi opus-5-5 (4/20): 250k vao + 25k ra = 1.0 + 0.5.
        Assert.Equal(1.5m, calc.EstimateRun("claude", "claude-opus-5-5", ModelTier.T3));
    }

    [Fact]
    public void EstimateRun_UnknownModel_FallsBackToConfiguredEstimate()
    {
        var calc = Calculator(cost: c => c.FallbackEstimateUsd = 0.75m);

        Assert.Equal(0.75m, calc.EstimateRun("codex", "who-knows", ModelTier.T2));
    }

    [Fact]
    public void StalePricingTable_WarnsOnce()
    {
        var logger = new ListLogger();
        var now = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var calc = Calculator(
            p =>
            {
                p.UpdatedOn = "2026-10-01";
                p.StaleAfterDays = 90;
            },
            logger: logger,
            time: new FixedTime(now)
        );

        calc.Calculate("claude", "claude-sonnet-5-5", 1, 1);
        calc.Calculate("claude", "claude-sonnet-5-5", 1, 1);

        Assert.Single(
            logger.Entries,
            e => e.Level == LogLevel.Warning && e.Message.Contains("last reviewed")
        );
    }

    [Fact]
    public void FreshPricingTable_DoesNotWarn()
    {
        var logger = new ListLogger();
        var calc = Calculator(
            p => p.UpdatedOn = "2026-10-06",
            logger: logger,
            time: new FixedTime(new DateTimeOffset(2026, 10, 12, 0, 0, 0, TimeSpan.Zero))
        );

        calc.Calculate("claude", "claude-sonnet-5-5", 1, 1);

        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public void DefaultPricingCoversEveryModelInTheRegistryDefaults()
    {
        var calc = Calculator();
        foreach (var tier in new RoutingOptions().Tiers.Values)
            Assert.True(
                calc.IsPriced(tier.Model),
                $"Pricing table has no entry for registry model '{tier.Model}'."
            );
    }

    internal sealed class FixedTime : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTime(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
