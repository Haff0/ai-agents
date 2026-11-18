using System.Text;
using System.Text.Json;

namespace Hrm.Evals;

/// <summary>
/// Import report for one <c>--import-eval</c> run, written next to the imported cases. It is a
/// separate artifact from the golden eval reports and never feeds <c>baseline-golden.json</c>.
/// </summary>
public static class ImportReport
{
    public const string JsonFileName = "import-report.json";
    public const string MarkdownFileName = "import-report.md";

    public static void Write(
        string directory,
        string source,
        int maxCases,
        ImportResult import,
        ControlReport? controls
    )
    {
        Directory.CreateDirectory(directory);
        var document = new Dictionary<string, object?>
        {
            ["source"] = source,
            ["maxCases"] = maxCases,
            ["limitReached"] = import.LimitReached,
            ["controlsRun"] = controls is not null,
            ["importedFromFile"] = import.Imported.Count,
            ["rejectedAtImport"] = import
                .Rejected.Select(r => new Dictionary<string, object?>
                {
                    ["line"] = r.Line,
                    ["sourceId"] = r.SourceId,
                    ["reason"] = r.Reason,
                })
                .ToArray(),
            ["accepted"] = (controls?.Accepted ?? ToUncontrolled(import))
                .Select(c => DescribeCase(c, controls is not null))
                .ToArray(),
            ["excludedByControl"] = (controls?.Excluded ?? Array.Empty<ControlledCase>())
                .Select(c => DescribeCase(c, true))
                .ToArray(),
        };
        File.WriteAllText(
            Path.Combine(directory, JsonFileName),
            JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true })
                + "\n",
            new UTF8Encoding(false)
        );
        File.WriteAllText(
            Path.Combine(directory, MarkdownFileName),
            BuildMarkdown(source, maxCases, import, controls),
            new UTF8Encoding(false)
        );
    }

    internal static string BuildMarkdown(
        string source,
        int maxCases,
        ImportResult import,
        ControlReport? controls
    )
    {
        var accepted = controls?.Accepted ?? ToUncontrolled(import);
        var excluded = controls?.Excluded ?? Array.Empty<ControlledCase>();
        var md = new StringBuilder();
        md.AppendLine($"# Eval import report: {Cell(source)}");
        md.AppendLine();
        md.AppendLine(
            "Imported cases are a separate group from the golden suite. `expectedTier` on them is an assumption, not a label."
        );
        md.AppendLine();
        md.AppendLine($"- Controls run: {(controls is null ? "no (skipped)" : "yes")}");
        md.AppendLine($"- Written from the file: {import.Imported.Count}");
        md.AppendLine($"- Rejected at import: {import.Rejected.Count}");
        md.AppendLine($"- Excluded by controls: {excluded.Count}");
        md.AppendLine(
            $"- Accepted{(controls is null ? " (controls not run)" : "")}: {accepted.Count}"
        );
        if (import.LimitReached)
            md.AppendLine($"- Stopped at --max-cases {maxCases}.");
        md.AppendLine();

        if (import.Rejected.Count > 0)
        {
            md.AppendLine("## Rejected at import");
            md.AppendLine();
            md.AppendLine("| Line | Source id | Reason |");
            md.AppendLine("|------|-----------|--------|");
            foreach (var r in import.Rejected)
                md.AppendLine($"| {r.Line} | {Cell(r.SourceId ?? "?")} | {Cell(r.Reason)} |");
            md.AppendLine();
        }

        if (excluded.Count > 0)
        {
            md.AppendLine("## Excluded by controls");
            md.AppendLine();
            md.AppendLine("| Case | Source id | Reference score | Reasons |");
            md.AppendLine("|------|-----------|-----------------|---------|");
            foreach (var e in excluded)
                md.AppendLine(
                    $"| {Cell(e.Case.Id)} | {Cell(e.Case.SourceId)} | {e.Control.ReferenceScore} | {Cell(string.Join(" ", e.Control.Reasons))} |"
                );
            md.AppendLine();
        }

        md.AppendLine("## Accepted");
        md.AppendLine();
        md.AppendLine("| Case | Source id | Reference score | Unsolved repo fails |");
        md.AppendLine("|------|-----------|-----------------|---------------------|");
        foreach (var a in accepted)
            md.AppendLine(
                $"| {Cell(a.Case.Id)} | {Cell(a.Case.SourceId)} | {(controls is null ? "n/a" : a.Control.ReferenceScore.ToString())} | {YesNo(a.Control.UnsolvedFails)} |"
            );
        return md.ToString();
    }

    // Controls skipped: every written case is reported as accepted-without-evidence.
    private static IReadOnlyList<ControlledCase> ToUncontrolled(ImportResult import) =>
        import
            .Imported.Select(i => new ControlledCase(
                i,
                new ControlResult(i.Id, true, 0, false, null, Array.Empty<string>())
            ))
            .ToArray();

    // Without controls there is no evidence, so score/flags are null rather than a misleading 0.
    private static Dictionary<string, object?> DescribeCase(ControlledCase c, bool controlled) =>
        new()
        {
            ["id"] = c.Case.Id,
            ["sourceId"] = c.Case.SourceId,
            ["referenceScore"] = controlled ? c.Control.ReferenceScore : null,
            ["emptyControlHeld"] = controlled ? c.Control.EmptyControlHeld : null,
            ["unsolvedFails"] = c.Control.UnsolvedFails,
            ["reasons"] = c.Control.Reasons,
        };

    private static string YesNo(bool? value) =>
        value switch
        {
            true => "yes",
            false => "no",
            null => "n/a",
        };

    // Source ids and reasons derive from the dataset: keep them inside one table cell.
    public static string Cell(string value) =>
        value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
