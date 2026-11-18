using System.Collections.Concurrent;
using System.Globalization;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Cost;

/// <summary>
/// Tính chi phí USD từ token và bảng giá cấu hình (<c>Pricing:Models</c>). Model không có giá thì chi phí là null kèm cảnh báo
/// (mỗi model chỉ cảnh báo một lần để không tràn log); bảng giá quá hạn rà soát cũng được cảnh báo một lần.
/// </summary>
public sealed class CostCalculator : ICostCalculator
{
    private const int Decimals = 6;

    private readonly PricingOptions _pricing;
    private readonly CostOptions _cost;
    private readonly ILogger<CostCalculator>? _logger;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, bool> _warnedModels = new(
        StringComparer.OrdinalIgnoreCase
    );
    private int _staleChecked;

    public CostCalculator(
        IOptions<PricingOptions> pricing,
        IOptions<CostOptions> cost,
        ILogger<CostCalculator>? logger = null,
        TimeProvider? time = null
    )
    {
        _pricing = pricing.Value;
        _cost = cost.Value;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public CliBilling BillingOf(string cli) =>
        !string.IsNullOrWhiteSpace(cli) && _pricing.Billing.TryGetValue(cli, out var b)
            ? b
            : CliBilling.PerToken;

    public bool IsPriced(string model) => TryGetPrice(model, out _);

    public CostResult Calculate(string cli, string model, long? inputTokens, long? outputTokens)
    {
        WarnIfPricingStale();

        if (BillingOf(cli) == CliBilling.Subscription)
            return new CostResult(
                null,
                CostBasis.Subscription,
                $"CLI '{cli}' is billed by subscription, not per token; tokens recorded, run counted."
            );

        if (inputTokens is null && outputTokens is null)
            return new CostResult(null, CostBasis.NoUsage, "No token usage available to price.");

        if (!TryGetPrice(model, out var price))
        {
            if (_warnedModels.TryAdd(model ?? string.Empty, true))
                _logger?.LogWarning(
                    "No pricing configured for model '{Model}' (Pricing:Models); cost left null. Add it to the pricing table.",
                    model
                );
            return new CostResult(
                null,
                CostBasis.UnknownModel,
                $"No pricing configured for model '{model}'."
            );
        }

        var usd =
            ((inputTokens ?? 0) * price.InputPer1M + (outputTokens ?? 0) * price.OutputPer1M)
            / 1_000_000m;
        return CostResult.Priced(Math.Round(usd, Decimals, MidpointRounding.AwayFromZero));
    }

    public decimal EstimateRun(string cli, string model, ModelTier tier)
    {
        if (BillingOf(cli) == CliBilling.Subscription)
            return 0m;

        if (!TryGetPrice(model, out var price))
            return Math.Max(0m, _cost.FallbackEstimateUsd);

        if (!_cost.TierEstimates.TryGetValue(tier, out var tokens))
            return Math.Max(0m, _cost.FallbackEstimateUsd);

        var usd =
            (tokens.InputTokens * price.InputPer1M + tokens.OutputTokens * price.OutputPer1M)
            / 1_000_000m;
        return Math.Round(usd, Decimals, MidpointRounding.AwayFromZero);
    }

    /// <summary>Khớp chính xác (không phân biệt hoa thường), rồi khớp tiền tố dài nhất ở ranh giới <c>-</c> (hậu tố ngày/phiên bản).</summary>
    private bool TryGetPrice(string? model, out ModelPrice price)
    {
        price = default!;
        if (string.IsNullOrWhiteSpace(model))
            return false;

        if (_pricing.Models.TryGetValue(model, out var exact))
        {
            price = exact;
            return true;
        }

        ModelPrice? best = null;
        var bestLength = -1;
        foreach (var (key, candidate) in _pricing.Models)
        {
            if (
                key.Length > bestLength
                && model.Length > key.Length
                && model.StartsWith(key, StringComparison.OrdinalIgnoreCase)
                && model[key.Length] == '-'
            )
            {
                best = candidate;
                bestLength = key.Length;
            }
        }

        if (best is null)
            return false;
        price = best;
        return true;
    }

    private void WarnIfPricingStale()
    {
        if (Interlocked.Exchange(ref _staleChecked, 1) == 1)
            return;
        if (_pricing.StaleAfterDays <= 0)
            return;
        if (
            !DateOnly.TryParseExact(
                _pricing.UpdatedOn,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var updated
            )
        )
        {
            _logger?.LogWarning(
                "Pricing:UpdatedOn '{Value}' is not a yyyy-MM-dd date; cannot tell whether prices are stale.",
                _pricing.UpdatedOn
            );
            return;
        }

        var age =
            DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime).DayNumber - updated.DayNumber;
        if (age > _pricing.StaleAfterDays)
            _logger?.LogWarning(
                "Pricing table was last reviewed {Age} days ago (Pricing:UpdatedOn={UpdatedOn}); cost figures may be stale.",
                age,
                _pricing.UpdatedOn
            );
    }
}
