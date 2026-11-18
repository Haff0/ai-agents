using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Domain.Cost;

namespace Hrm.Evals;

public sealed record EvalBudgetSnapshot(
    decimal LimitUsd,
    int MaxCalls,
    decimal AccountedUsd,
    int Calls,
    string? StopReason
);

public sealed class EvalBudgetException(string reason) : Exception(reason);

/// <summary>Shared admission budget for implementer, triage and judge calls. Unknown costs stop further calls.</summary>
public sealed class EvalBudget
{
    private readonly object _gate = new();
    private readonly decimal _limit;
    private readonly int _maxCalls;
    private readonly ICostCalculator _calculator;
    private readonly Dictionary<string, IUsageParser> _parsers;
    private decimal _accounted;
    private int _calls;
    private string? _stop;

    public EvalBudget(
        decimal limit,
        int maxCalls,
        ICostCalculator calculator,
        IEnumerable<IUsageParser> parsers
    )
    {
        if (limit <= 0 || maxCalls < 1 || maxCalls > 1000)
            throw new ArgumentException("Positive USD budget and 1..1000 calls required.");
        _limit = limit;
        _maxCalls = maxCalls;
        _calculator = calculator;
        _parsers = parsers.ToDictionary(p => p.Cli, StringComparer.OrdinalIgnoreCase);
    }

    public EvalBudgetSnapshot Snapshot
    {
        get
        {
            lock (_gate)
                return new(_limit, _maxCalls, _accounted, _calls, _stop);
        }
    }

    public async Task<AiCliResult> RunAsync(
        IAiCliRunner runner,
        AiCliRequest request,
        ModelTier tier,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        var subscription = _calculator.BillingOf(request.Cli) == CliBilling.Subscription;
        var reserve = _calculator.EstimateRun(request.Cli, request.Model, tier);
        if (reserve < 0 || (!subscription && reserve == 0))
            throw new EvalBudgetException("InvalidReservation");
        lock (_gate)
        {
            if (_stop is not null || _calls >= _maxCalls || reserve > _limit - _accounted)
            {
                _stop ??= "EvalBudgetExceeded";
                throw new EvalBudgetException(_stop);
            }
            _calls++;
            _accounted += reserve;
        }
        try
        {
            var result = await runner.RunAsync(request, ct);
            var usage = _parsers.TryGetValue(request.Cli, out var parser)
                ? parser.Parse(result.Stdout, result.Stderr)
                : null;
            var cost = subscription ? 0m : usage?.CostUsd;
            if (
                cost is null
                && usage is { TotalOnly: false, InputTokens: not null, OutputTokens: not null }
            )
                cost = _calculator
                    .Calculate(
                        request.Cli,
                        usage.Model ?? request.Model,
                        usage.InputTokens,
                        usage.OutputTokens
                    )
                    .CostUsd;
            lock (_gate)
            {
                if (cost is null || cost < 0)
                    _stop = "UnknownCallCost"; // Keep reservation; never treat unknown as free.
                else
                {
                    _accounted += cost.Value - reserve;
                    if (_accounted > _limit)
                        _stop = "ReportedCostExceededBudget";
                }
            }
            return result;
        }
        catch
        {
            lock (_gate)
                _stop = "InterruptedCallCostUnknown";
            throw;
        }
    }
}
