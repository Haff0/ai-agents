using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Evals;

public sealed class EvalTriageConfiguration
{
    public string Cli { get; set; } = "";
    public string Model { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 5;
}

public sealed record EvalStageUsage(
    string Cli,
    string Model,
    int Calls,
    long? InputTokens,
    long? OutputTokens,
    decimal? CostUsd,
    long DurationMs,
    string? Error
);

/// <summary>Wrap production CliTriageModel with the experiment budget and capture its stage usage.</summary>
public sealed class EvalTriageMeter(
    IAiCliRunner runner,
    EvalBudget budget,
    ICostCalculator calculator,
    IEnumerable<IUsageParser> parsers
) : IAiCliRunner
{
    public EvalStageUsage? Current { get; private set; }

    public void Reset() => Current = null;

    public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
    {
        var before = budget.Snapshot.Calls;
        try
        {
            var result = await budget.RunAsync(runner, request, ModelTier.T0, ct);
            var parser = parsers.FirstOrDefault(p =>
                string.Equals(p.Cli, request.Cli, StringComparison.OrdinalIgnoreCase)
            );
            var usage = parser?.Parse(result.Stdout, result.Stderr);
            decimal? cost =
                calculator.BillingOf(request.Cli) == CliBilling.Subscription
                    ? null
                    : usage?.CostUsd;
            if (
                cost is null
                && usage is { InputTokens: not null, OutputTokens: not null, TotalOnly: false }
            )
                cost = calculator
                    .Calculate(
                        request.Cli,
                        usage.Model ?? request.Model,
                        usage.InputTokens,
                        usage.OutputTokens
                    )
                    .CostUsd;
            Current = new(
                request.Cli,
                usage?.Model ?? request.Model,
                1,
                usage?.InputTokens,
                usage?.OutputTokens,
                cost,
                (long)result.Duration.TotalMilliseconds,
                result.ExitCode != 0 || result.TimedOut ? "TriageRunFailed" : null
            );
            return result;
        }
        catch
        {
            Current = new(
                request.Cli,
                request.Model,
                budget.Snapshot.Calls - before,
                null,
                null,
                null,
                0,
                "TriageInterruptedOrBlocked"
            );
            throw;
        }
    }
}
