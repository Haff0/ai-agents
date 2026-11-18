using System.Text;
using System.Text.Json;

namespace Hrm.Evals;

public static class EvalReports
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public const string ImportedResultsFile = "eval-results-imported.json";

    /// <summary>
    /// Cases imported from an external benchmark (plan 046) are reported as a separate group:
    /// <c>eval-results.json</c> and the first table of <c>report.md</c> hold the other results
    /// exactly as before, so a golden-only run is byte-identical with or without imported cases.
    /// </summary>
    public static void Write(string outputDirectory, IReadOnlyList<EvalResult> results)
    {
        Directory.CreateDirectory(outputDirectory);
        var golden = results.Where(x => !EvalCaseImporter.IsImportedId(x.CaseId)).ToArray();
        var imported = results.Where(x => EvalCaseImporter.IsImportedId(x.CaseId)).ToArray();
        File.WriteAllText(
            Path.Combine(outputDirectory, "eval-results.json"),
            JsonSerializer.Serialize(golden, JsonOptions) + Environment.NewLine
        );
        var importedFile = Path.Combine(outputDirectory, ImportedResultsFile);
        if (imported.Length > 0)
            File.WriteAllText(
                importedFile,
                JsonSerializer.Serialize(imported, JsonOptions) + Environment.NewLine
            );
        else if (File.Exists(importedFile))
            File.Delete(importedFile); // a reused output directory must not show an old group

        var md = new StringBuilder();
        md.AppendLine("# Evaluation smoke report").AppendLine();
        md.AppendLine(
            "GoldenFixtureRunner is deterministic, **not real model quality or cost**. Token/cost values are unknown."
        );
        md.AppendLine();
        AppendTable(md, golden);
        if (imported.Length > 0)
        {
            md.AppendLine();
            md.AppendLine("## Imported cases (separate group)").AppendLine();
            md.AppendLine(
                "Imported from an external benchmark with `--import-eval`. Reported apart from the golden suite and excluded from `evals/baseline-golden.json`. "
                    + "Their `expectedTier` is an assumption, not a label, and a fixture run says nothing about model quality."
            );
            md.AppendLine();
            AppendTable(md, imported);
        }
        File.WriteAllText(Path.Combine(outputDirectory, "report.md"), md.ToString());
    }

    private static void AppendTable(StringBuilder md, IEnumerable<EvalResult> rows)
    {
        md.AppendLine("| Case | Model | Tier | Pass | Score | Duration (ms) | Cost USD |");
        md.AppendLine("|---|---|---|---|---:|---:|---:|");
        foreach (var result in rows.OrderBy(x => x.CaseId, StringComparer.Ordinal))
            md.AppendLine(
                $"| {result.CaseId} | {result.Model} | {result.Tier} | {(result.Passed ? "yes" : "no")} | {result.Score} | {result.DurationMs} | n/a |"
            );
    }

    public static IReadOnlyDictionary<string, int> LoadBaseline(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var root = doc.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 1)
            throw new FormatException("Unknown eval baseline version.");
        return root.GetProperty("minimumScores")
            .EnumerateObject()
            .ToDictionary(x => x.Name, x => x.Value.GetInt32(), StringComparer.Ordinal);
    }

    public static bool MeetsBaseline(
        IReadOnlyList<EvalResult> results,
        IReadOnlyDictionary<string, int> baseline
    )
    {
        // Imported cases have no golden baseline entry; they must not change the verdict.
        var actual = results
            .Where(x => !EvalCaseImporter.IsImportedId(x.CaseId))
            .ToDictionary(x => x.CaseId, StringComparer.Ordinal);
        return actual.Count > 0
            && baseline.Count > 0
            && actual.Count == baseline.Count
            && baseline.All(kv =>
                actual.TryGetValue(kv.Key, out var r) && r.Passed && r.Score >= kv.Value
            );
    }
}
