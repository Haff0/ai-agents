namespace Hrm.Evals;

/// <summary>
/// <c>--import-eval --source &lt;name&gt; --input &lt;file.jsonl&gt; --output &lt;dir&gt; [--max-cases N] [--controls run|skip]</c>.
/// Offline: reads a local file, never contacts a dataset host. Controls (default <c>run</c>) execute
/// the case's own <c>check.sh</c>/<c>expect.sh</c> through <c>bash</c> without a sandbox, so only
/// import trusted files and keep credentials out of the environment. They call no AI.
/// </summary>
public static class EvalImportCommand
{
    public static bool Matches(string[] args) => args.Length > 0 && args[0] == "--import-eval";

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        if (
            !TryParse(
                args,
                out var source,
                out var input,
                out var output,
                out var maxCases,
                out var runControls
            )
        )
        {
            Console.Error.WriteLine(
                "Usage: Hrm.Evals --import-eval --source <name> --input <file.jsonl> --output <dir> [--max-cases <1..1000>] [--controls run|skip]"
            );
            return 2;
        }
        if (!File.Exists(input))
        {
            Console.Error.WriteLine("Import input file not found.");
            return 2;
        }
        var result = await EvalCaseImporter.ImportAsync(input, source, output, maxCases, ct);
        var controls = runControls ? await ControlChecker.CheckImportedAsync(result, ct) : null;
        ImportReport.Write(
            Path.GetFullPath(Path.Combine(output, source)),
            source,
            maxCases,
            result,
            controls
        );

        var accepted = controls?.Accepted.Count ?? result.Imported.Count;
        Console.WriteLine(
            $"Eval import: {result.Imported.Count} written, {result.Rejected.Count} rejected at import"
                + (
                    controls is null
                        ? ", controls skipped (no evidence the cases are usable)"
                        : $", {controls.Excluded.Count} excluded by controls, {accepted} accepted"
                )
                + (result.LimitReached ? $", stopped at --max-cases {maxCases}." : ".")
        );
        foreach (var r in result.Rejected)
            Console.WriteLine($"  line {r.Line} [{r.SourceId ?? "?"}]: {r.Reason}");
        foreach (var e in controls?.Excluded ?? Array.Empty<ControlledCase>())
            Console.WriteLine(
                $"  excluded {e.Case.Id} [{e.Case.SourceId}]: {string.Join(" ", e.Control.Reasons)}"
            );
        return accepted > 0 ? 0 : 1;
    }

    private static bool TryParse(
        string[] args,
        out string source,
        out string input,
        out string output,
        out int maxCases,
        out bool runControls
    )
    {
        source = input = output = "";
        maxCases = EvalCaseImporter.DefaultMaxCases;
        runControls = true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || !seen.Add(args[i]))
                return false;
            switch (args[i])
            {
                case "--source":
                    source = args[i + 1];
                    break;
                case "--input":
                    input = args[i + 1];
                    break;
                case "--output":
                    output = args[i + 1];
                    break;
                case "--max-cases":
                    if (!int.TryParse(args[i + 1], out maxCases))
                        return false;
                    break;
                case "--controls":
                    if (args[i + 1] is not ("run" or "skip"))
                        return false;
                    runControls = args[i + 1] == "run";
                    break;
                default:
                    return false;
            }
        }
        return source.Length > 0 && input.Length > 0 && output.Length > 0;
    }
}
