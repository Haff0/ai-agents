using ConnectAI.Cli.Usage;
using Hrm.Application.Abstractions.Cost;

namespace Hrm.Infrastructure.Cost;

/// <summary>Maps a ConnectAI CLI usage parser (<see cref="ConnectAI.Abstractions.AiUsage"/>) to Hrm's <see cref="IUsageParser"/>/<see cref="UsageReport"/>.</summary>
public sealed class CliUsageParserAdapter(ICliUsageParser inner) : IUsageParser
{
    public string Cli => inner.Cli;

    public UsageReport? Parse(string stdout, string stderr)
    {
        var usage = inner.Parse(stdout, stderr);
        return usage is null
            ? null
            : new UsageReport(
                usage.InputTokens,
                usage.OutputTokens,
                usage.ReportedCostUsd,
                usage.Model,
                usage.TotalOnly
            );
    }
}
