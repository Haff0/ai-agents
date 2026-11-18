using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Evals;

public sealed record RouterLabelReport(int Runs, int Exact, int Under, int Over)
{
    public decimal? Accuracy => Runs == 0 ? null : (decimal)Exact / Runs;
}

public sealed record HumanEvalLabel(string CaseId, string Variant, bool Accept);

public sealed record JudgeCalibration(
    int LabeledCases,
    int ComparedCases,
    int Agreements,
    decimal? Agreement,
    bool Sufficient,
    bool Passed
);

public static class EvalEvidence
{
    public static RouterLabelReport Routing(
        IEnumerable<EvalSample> samples,
        IReadOnlyDictionary<string, ModelTier> labels
    )
    {
        var decisions = samples
            .Where(s => labels.ContainsKey(s.Result.CaseId))
            .Select(s =>
            {
                if (!Enum.TryParse<ModelTier>(s.Result.Tier, out var tier) || !Enum.IsDefined(tier))
                    throw new FormatException("Invalid recorded tier.");
                return (int)tier - (int)labels[s.Result.CaseId];
            })
            .ToArray();
        return new(
            decisions.Length,
            decisions.Count(d => d == 0),
            decisions.Count(d => d < 0),
            decisions.Count(d => d > 0)
        );
    }

    public static JudgeCalibration Calibrate(
        IEnumerable<EvalSample> samples,
        IReadOnlyList<HumanEvalLabel> labels,
        int minimumSamples = 10,
        decimal minimumAgreement = 0.8m
    )
    {
        if (
            minimumSamples < 1
            || minimumAgreement is < 0 or > 1
            || labels.Select(l => (l.CaseId, l.Variant)).Distinct().Count() != labels.Count
        )
            throw new ArgumentException("Invalid calibration labels or thresholds.");
        var votes = samples
            .GroupBy(s => (s.Result.CaseId, s.Variant))
            .ToDictionary(
                g => g.Key,
                g =>
                    g.All(s => s.Result.Judge is { Valid: true })
                        ? g.Count(s => s.Result.Judge!.Passed) > g.Count() / 2
                        : (bool?)null
            );
        var compared = 0;
        var agreements = 0;
        foreach (var label in labels)
        {
            if (
                !votes.TryGetValue((label.CaseId, label.Variant), out var decision)
                || decision is null
            )
                continue;
            compared++;
            if (decision == label.Accept)
                agreements++;
        }
        decimal? ratio = compared == 0 ? null : (decimal)agreements / compared;
        var enough = labels.Count >= minimumSamples && compared == labels.Count;
        return new(
            labels.Count,
            compared,
            agreements,
            ratio,
            enough,
            enough && ratio >= minimumAgreement
        );
    }

    public static void WriteRouting(
        string directory,
        IReadOnlyList<EvalSample> samples,
        IReadOnlyDictionary<string, ModelTier> labels,
        bool isFixture,
        bool completed = true
    )
    {
        Directory.CreateDirectory(directory);
        var routing = Routing(samples, labels);
        File.WriteAllText(
            Path.Combine(directory, "router-labels.json"),
            JsonSerializer.Serialize(
                new
                {
                    IsFixture = isFixture,
                    Completed = completed,
                    routing.Runs,
                    routing.Exact,
                    routing.Under,
                    routing.Over,
                    routing.Accuracy,
                },
                new JsonSerializerOptions { WriteIndented = true }
            ) + "\n"
        );
        var md = new StringBuilder("# Router label diagnostic\n\n");
        md.AppendLine(
            $"{routing.Runs} decisions: {routing.Exact} match, {routing.Under} below label, {routing.Over} above label.\n"
        );
        md.AppendLine(
            "Expected tiers are authored case labels. This diagnostic alone does not prove model quality or justify router changes.\n"
        );
        md.AppendLine("| Variant | Case | Expected | Selected | Outcome |")
            .AppendLine("|---|---|---|---|---|");
        foreach (var sample in samples.Where(s => labels.ContainsKey(s.Result.CaseId)))
            md.AppendLine(
                $"| {Safe(sample.Variant)} | {Safe(sample.Result.CaseId)} | {labels[sample.Result.CaseId]} | {Safe(sample.Result.Tier)} | {(sample.Result.Passed ? "pass" : "fail")} |"
            );
        File.WriteAllText(Path.Combine(directory, "router-labels.md"), md.ToString());
        var recommendation = new StringBuilder("# Tier/model evidence\n\n");
        recommendation.AppendLine(
            "Only completed provider experiments with at least 3 passing repetitions per case/configuration and known total costs qualify. Synthetic controls never qualify.\n"
        );
        var qualified =
            isFixture || !completed
                ? Array.Empty<EvalSummary>()
                : EvalComparison
                    .Summarize(samples)
                    .Where(s => s.Runs >= 3 && s.Passed == s.Runs && s.TotalCostUsd.HasValue)
                    .ToArray();
        if (qualified.Length == 0)
            recommendation.AppendLine(
                "Insufficient live evidence. Retain current registry rules; do not infer cheaper tiers from fixture scores."
            );
        foreach (var group in qualified.GroupBy(s => s.CaseId))
        {
            var best = group
                .OrderBy(s => s.TotalCostUsd / s.Runs)
                .ThenBy(s => s.MedianDurationMs)
                .First();
            recommendation.AppendLine(
                $"- {Safe(group.Key)}: lowest observed cost among qualifying configurations: {Safe(best.Variant)}, model {Safe(best.Model)}, tier {Safe(best.Tier)}, prompt {Safe(best.PromptVersion)}. Evidence: comparison.json, {best.Runs} passing runs. Limited to tested configurations."
            );
        }
        File.WriteAllText(Path.Combine(directory, "recommendations.md"), recommendation.ToString());
    }

    private static string Safe(string value) =>
        value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
