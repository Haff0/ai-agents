using System.Text;
using Hrm.Application.Features.Dispatch;

namespace Hrm.Application.Abstractions.GitHost;

/// <summary>PR body contains metadata only; never include raw prompts, patches or build logs.</summary>
public static class PrDescriptionBuilder
{
    public static string Build(DispatchReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!report.Green || report.IntegrationBranch is null)
            throw new InvalidOperationException(
                "Only a fully accepted and verified plan can be published."
            );

        var sb = new StringBuilder();
        sb.AppendLine("## AI integration report");
        sb.AppendLine();
        sb.AppendLine($"- Plan: `{report.PlanId}`");
        sb.AppendLine($"- Source: `{report.IntegrationBranch}`");
        sb.AppendLine($"- Target: `{report.BaseBranch}`");
        sb.AppendLine($"- Build/test: **passed**");
        sb.AppendLine($"- Packages accepted: {report.Accepted}/{report.Packages.Count}");
        sb.AppendLine(
            report.Cost is { } cost
                ? $"- Cost: {cost.TotalCostUsd.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)} USD ({cost.PricedRuns}/{cost.Runs} priced runs)"
                : "- Cost: not provided by dispatch report (no estimate fabricated)"
        );
        sb.AppendLine();
        sb.AppendLine("| Package | Status | CLI / model | Tier | Reviews |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var p in report.Packages)
            sb.AppendLine(
                $"| {Cell(p.Id)} | {Cell(p.Status)} | {Cell(p.Cli)}/{Cell(p.Model)} | {Cell(p.Tier)} | {p.ReviewRounds} |"
            );
        sb.AppendLine();
        sb.AppendLine("## Human review");
        sb.AppendLine("- [ ] Inspect code changes and any security-sensitive files");
        sb.AppendLine("- [ ] Check tests in CI and verify the behavior manually");
        sb.AppendLine("- [ ] Approve and merge by a human maintainer (never by the agent)");
        return sb.ToString();
    }

    private static string Cell(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "-";
        return text.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
    }
}
