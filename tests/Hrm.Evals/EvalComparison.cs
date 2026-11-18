using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Evals;

/// <summary>A named configuration and its runner. The caller selects mock or real runners explicitly.</summary>
public sealed record EvalVariant(
    string Name,
    string PromptVersion,
    IModelRouter Router,
    Func<EvalCase, IAiCliRunner> RunnerFactory
)
{
    public IAgentPrompts? Prompts { get; init; }
    public string PromptPrefix { get; init; } = "";
    public EvalTriageMeter? TriageMeter { get; init; }
}

public sealed record EvalSample(string Variant, int Repetition, EvalResult Result);

public sealed record EvalSummary(
    string Variant,
    string CaseId,
    string Model,
    string Tier,
    string PromptVersion,
    int Runs,
    int Passed,
    decimal MedianScore,
    int MinScore,
    int MaxScore,
    decimal MedianDurationMs,
    decimal? TotalCostUsd,
    long? TotalInputTokens,
    long? TotalOutputTokens
)
{
    public decimal PassRate => Runs == 0 ? 0 : Math.Round((decimal)Passed * 100 / Runs, 2);
}

/// <summary>Repeatable experiment infrastructure; does not imply that a fixture comparison measures real AI quality.</summary>
public static class EvalComparison
{
    public const int MaximumRuns = 200;

    public static async Task<IReadOnlyList<EvalSample>> RunAsync(
        IReadOnlyList<EvalCase> cases,
        IReadOnlyList<EvalVariant> variants,
        int repeats,
        CancellationToken ct,
        IEnumerable<IUsageParser>? usageParsers = null,
        ICostCalculator? calculator = null,
        EvalBudget? budget = null,
        Hrm.Application.Abstractions.Validation.IRunResultValidator? validator = null,
        Func<IReadOnlyList<EvalSample>, Task>? checkpoint = null,
        IEvalJudge? judge = null
    )
    {
        if (
            cases.Count == 0
            || variants.Count == 0
            || repeats < 1
            || repeats > 5
            || (long)cases.Count * variants.Count * repeats > MaximumRuns
            || variants.Any(v =>
                string.IsNullOrWhiteSpace(v.Name) || string.IsNullOrWhiteSpace(v.PromptVersion)
            )
            || variants.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count()
                != variants.Count
        )
            throw new ArgumentException(
                "Invalid experiment or run count (limit 200, repeat 1..5)."
            );

        var samples = new List<EvalSample>(cases.Count * variants.Count * repeats);
        foreach (var variant in variants)
        {
            var runner = new EvalRunner(
                variant.Router,
                variant.RunnerFactory,
                usageParsers,
                calculator,
                budget,
                validator,
                variant.PromptPrefix,
                judge,
                variant.TriageMeter,
                variant.Prompts
            );
            for (var repetition = 1; repetition <= repeats; repetition++)
            {
                foreach (var testCase in cases)
                {
                    ct.ThrowIfCancellationRequested();
                    var result = await runner.RunAsync(testCase, variant.PromptVersion, ct);
                    samples.Add(new EvalSample(variant.Name, repetition, result));
                    if (checkpoint is not null)
                        await checkpoint(samples);
                }
            }
        }
        return samples;
    }

    public static IReadOnlyList<EvalSummary> Summarize(IEnumerable<EvalSample> samples) =>
        samples
            .GroupBy(x =>
                (x.Variant, x.Result.CaseId, x.Result.Model, x.Result.Tier, x.Result.PromptVersion)
            )
            .OrderBy(g => g.Key.Variant, StringComparer.Ordinal)
            .ThenBy(g => g.Key.CaseId, StringComparer.Ordinal)
            .Select(g =>
            {
                var scores = g.Select(x => x.Result.Score).OrderBy(x => x).ToArray();
                var durations = g.Select(x => x.Result.TotalDurationMs).OrderBy(x => x).ToArray();
                var costs = g.Select(x => x.Result.TotalCostUsd).ToArray();
                var inputs = g.Select(x => x.Result.TotalInputTokens).ToArray();
                var outputs = g.Select(x => x.Result.TotalOutputTokens).ToArray();
                return new EvalSummary(
                    g.Key.Variant,
                    g.Key.CaseId,
                    g.Key.Model,
                    g.Key.Tier,
                    g.Key.PromptVersion,
                    g.Count(),
                    g.Count(x => x.Result.Passed),
                    Median(scores),
                    scores[0],
                    scores[^1],
                    Median(durations),
                    costs.All(x => x.HasValue) ? costs.Sum(x => x!.Value) : null,
                    inputs.All(x => x.HasValue) ? inputs.Sum(x => x!.Value) : null,
                    outputs.All(x => x.HasValue) ? outputs.Sum(x => x!.Value) : null
                );
            })
            .ToArray();

    public static bool MeetsBaseline(
        IEnumerable<EvalSummary> summaries,
        IReadOnlyDictionary<string, int> baseline,
        string variantName
    )
    {
        var matching = summaries.Where(x => x.Variant == variantName).ToArray();
        return baseline.Count > 0
            && matching.Length == baseline.Count
            && matching.Select(x => x.CaseId).Distinct(StringComparer.Ordinal).Count()
                == baseline.Count
            && matching.All(x =>
                baseline.TryGetValue(x.CaseId, out var minimum)
                && x.Passed == x.Runs
                && x.MedianScore >= minimum
            );
    }

    public static void Write(
        string directory,
        IReadOnlyList<EvalSample> samples,
        bool isFixture = true
    )
    {
        Directory.CreateDirectory(directory);
        var summary = Summarize(samples);
        File.WriteAllText(
            Path.Combine(directory, "comparison.json"),
            JsonSerializer.Serialize(
                new
                {
                    IsFixture = isFixture,
                    Samples = samples,
                    Summary = summary,
                },
                new JsonSerializerOptions { WriteIndented = true }
            ) + Environment.NewLine
        );
        var md = new StringBuilder("# Evaluation comparison\n\n");
        if (isFixture)
            md.AppendLine(
                "**SYNTHETIC CONTROL:** fake fixture results do NOT measure real AI quality or billing.\n"
            );
        else
            md.AppendLine(
                "Provider-reported token/cost information may be missing; unknown values are **n/a**, not zero.\n"
            );
        md.AppendLine(
            "| Variant | Case | Model | Tier | Prompt | Repeats | Pass rate | Median score (min–max) | Median ms | Total USD |"
        );
        md.AppendLine("|---|---|---|---|---|---:|---:|---:|---:|---:|");
        foreach (var s in summary)
            md.AppendLine(
                $"| {s.Variant} | {s.CaseId} | {s.Model} | {s.Tier} | {s.PromptVersion} | {s.Runs} | {s.PassRate:0.##}% | {s.MedianScore:0.##} ({s.MinScore}–{s.MaxScore}) | {s.MedianDurationMs:0.##} | {(s.TotalCostUsd.HasValue ? s.TotalCostUsd.Value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) : "n/a")} |"
            );
        if (samples.Any(s => s.Result.Judge is not null))
        {
            md.AppendLine("\nCosts/token totals include judge calls when both stages are known.\n");
            md.AppendLine(
                "| Variant | Case | Judge model | Rubric | Valid | Median (min–max) | Calls |"
            );
            md.AppendLine("|---|---|---|---|---|---|---:|");
            foreach (var sample in samples.Where(s => s.Result.Judge is not null))
            {
                var j = sample.Result.Judge!;
                md.AppendLine(
                    $"| {sample.Variant} | {sample.Result.CaseId} | {j.Model} | {j.RubricVersion} | {j.Valid} | {j.MedianScore} ({j.MinScore}–{j.MaxScore}) | {j.Calls} |"
                );
            }
        }
        File.WriteAllText(Path.Combine(directory, "comparison.md"), md.ToString());
        static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var csv = new StringBuilder(
            "variant,case,model,tier,prompt_version,runs,passed,median_score\n"
        );
        foreach (var s in summary)
            csv.AppendLine(
                string.Join(
                    ",",
                    new[]
                    {
                        Csv(s.Variant),
                        Csv(s.CaseId),
                        Csv(s.Model),
                        Csv(s.Tier),
                        Csv(s.PromptVersion),
                        s.Runs.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        s.Passed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        s.MedianScore.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    }
                )
            );
        File.WriteAllText(Path.Combine(directory, "comparison.csv"), csv.ToString());
        WriteChart(Path.Combine(directory, "quality-cost.svg"), samples, isFixture);
    }

    private static void WriteChart(string path, IReadOnlyList<EvalSample> samples, bool fixture)
    {
        var points = samples
            .GroupBy(s => s.Variant)
            .Select(g => new
            {
                Name = g.Key,
                Pass = g.Count(s => s.Result.Passed) * 100m / g.Count(),
                Cost = g.All(s => s.Result.TotalCostUsd.HasValue)
                    ? g.Sum(s => s.Result.TotalCostUsd!.Value)
                    : (decimal?)null,
            })
            .ToArray();
        var max = Math.Max(
            0.000001m,
            points.Where(p => p.Cost.HasValue).Select(p => p.Cost!.Value).DefaultIfEmpty(0).Max()
        );
        static string N(decimal value) =>
            value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        static string E(string text) => System.Net.WebUtility.HtmlEncode(text);
        var svg = new StringBuilder(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"760\" height=\"380\" viewBox=\"0 0 760 380\"><rect width=\"760\" height=\"380\" fill=\"white\"/>"
        );
        svg.Append(
            $"<text x=\"60\" y=\"25\">{(fixture ? "Synthetic controls" : "Provider eval")}: pass rate versus total USD</text>"
        );
        svg.Append(
            "<path d=\"M60 50V300H620\" fill=\"none\" stroke=\"black\"/><text x=\"10\" y=\"60\">100%</text><text x=\"15\" y=\"300\">0%</text><text x=\"60\" y=\"325\">0 USD</text>"
        );
        svg.Append($"<text x=\"580\" y=\"325\">{N(max)} USD</text>");
        foreach (var p in points.Where(p => p.Cost.HasValue))
        {
            var x = 60 + p.Cost!.Value / max * 540;
            var y = 300 - p.Pass * 2.4m;
            svg.Append(
                $"<circle cx=\"{N(x)}\" cy=\"{N(y)}\" r=\"5\" fill=\"#2563eb\"/><text x=\"{N(x + 7)}\" y=\"{N(y - 8)}\">{E(p.Name)}</text>"
            );
        }
        svg.Append(
            $"<text x=\"60\" y=\"355\">Unknown cost (omitted): {E(string.Join(", ", points.Where(p => !p.Cost.HasValue).Select(p => p.Name)))}</text></svg>"
        );
        File.WriteAllText(path, svg.ToString());
    }

    private static decimal Median(IReadOnlyList<int> ordered) =>
        ordered.Count % 2 == 1
            ? ordered[ordered.Count / 2]
            : ((decimal)ordered[ordered.Count / 2 - 1] + ordered[ordered.Count / 2]) / 2;

    private static decimal Median(IReadOnlyList<long> ordered) =>
        ordered.Count % 2 == 1
            ? ordered[ordered.Count / 2]
            : ((decimal)ordered[ordered.Count / 2 - 1] + ordered[ordered.Count / 2]) / 2;
}
