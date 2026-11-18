using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Infrastructure.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Evals;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        EvalPromptSelection selection;
        try
        {
            selection = EvalPromptSelection.Extract(ref args);
        }
        catch (FormatException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        if (
            args.Length == 7
            && args[0] == "--decompose"
            && args[1] == "--cases"
            && args[3] == "--output"
            && args[5] == "--baseline"
        )
            return EvalDecompose.Run(args[2], args[4], args[6]);
        if (selection.Versions.Count > 0 && args.FirstOrDefault() == "--calibrate")
            return 2;
        if (EvalImportCommand.Matches(args))
        {
            try
            {
                return await EvalImportCommand.RunAsync(args, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Eval import failed: {ex.GetType().Name}: {ex.Message}");
                return 1;
            }
        }
        if (
            args.Length == 7
            && args[0] == "--calibrate"
            && args[1] == "--experiment"
            && args[3] == "--labels"
            && args[5] == "--output"
        )
        {
            try
            {
                return EvalCalibrationCommand.Run(args[2], args[4], args[6]);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Calibration failed: {ex.GetType().Name}");
                return 1;
            }
        }
        if (
            args.Length == 7
            && args[0] == "--live"
            && args[1] == "--config"
            && args[3] == "--cases"
            && args[5] == "--output"
        )
        {
            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cancellation.Cancel();
            };
            try
            {
                return await EvalLiveApp.RunAsync(
                    args[2],
                    args[4],
                    args[6],
                    cancellation.Token,
                    selection
                );
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Live eval failed: {ex.GetType().Name}");
                return 1;
            }
        }
        var smoke =
            args.Length == 7
            && args[0] == "--fake"
            && args[1] == "--cases"
            && args[3] == "--output"
            && args[5] == "--baseline";
        var repetitions = 0;
        var compare =
            args.Length == 7
            && args[0] == "--fake-compare"
            && args[1] == "--cases"
            && args[3] == "--output"
            && args[5] == "--repeat"
            && int.TryParse(args[6], out repetitions);
        if ((!smoke && !compare) || (smoke && selection.Versions.Count > 1))
        {
            Console.Error.WriteLine(
                "Usage: Hrm.Evals --fake --cases <dir> --output <dir> --baseline <file>"
            );
            Console.Error.WriteLine(
                "   or: Hrm.Evals --fake-compare --cases <dir> --output <dir> --repeat <1..5>"
            );
            Console.Error.WriteLine(
                "   or: Hrm.Evals --live --config <file> --cases <dir> --output <dir>"
            );
            Console.Error.WriteLine(
                "   or: Hrm.Evals --calibrate --experiment <history.json> --labels <file> --output <dir>"
            );
            Console.Error.WriteLine(
                "   or: Hrm.Evals --import-eval --source <name> --input <file.jsonl> --output <dir> [--max-cases <N>] [--controls run|skip]"
            );
            Console.Error.WriteLine(
                "Optional: --prompt-version <N|N,M> [--prompts <dir>]. Two versions require --fake-compare or --live. Offline modes use no AI credentials. --live invokes configured providers with a mandatory budget."
            );
            return 2;
        }
        try
        {
            var cases = EvalCaseLoader.LoadAll(args[2]);
            var options = Options.Create(new RoutingOptions());
            var router = new ModelRouter(new OfflineTriage(), new RuleBasedGuard(options), options);
            if (compare)
            {
                var variants = new[]
                {
                    new EvalVariant(
                        "reference-control",
                        "fixture-v1",
                        router,
                        c => new GoldenFixtureRunner(c)
                    ),
                    new EvalVariant(
                        "empty-control",
                        "fixture-v1",
                        router,
                        _ => new NoChangeRunner()
                    ),
                };
                if (selection.Versions.Count > 0)
                    variants = selection
                        .Versions.SelectMany(version =>
                            new[]
                            {
                                new EvalVariant(
                                    $"reference-control-v{version}",
                                    $"executor/run.v{version}",
                                    router,
                                    c => new GoldenFixtureRunner(c)
                                )
                                {
                                    Prompts = selection.Create(version),
                                },
                                new EvalVariant(
                                    $"empty-control-v{version}",
                                    $"executor/run.v{version}",
                                    router,
                                    _ => new NoChangeRunner()
                                )
                                {
                                    Prompts = selection.Create(version),
                                },
                            }
                        )
                        .ToArray();
                var samples = await EvalComparison.RunAsync(
                    cases,
                    variants,
                    repetitions,
                    CancellationToken.None
                );
                EvalComparison.Write(args[4], samples);
                Console.WriteLine(
                    $"Eval comparison (synthetic): {samples.Count} runs, {samples.Count(x => x.Result.Passed)} passes."
                );
                return
                    variants
                        .Where(v =>
                            v.Name.StartsWith("reference-control", StringComparison.Ordinal)
                        )
                        .All(v =>
                            EvalComparison.MeetsBaseline(
                                EvalComparison.Summarize(samples),
                                cases.ToDictionary(c => c.Id, _ => 100, StringComparer.Ordinal),
                                v.Name
                            )
                        )
                    && samples
                        .Where(s => s.Variant.StartsWith("empty-control", StringComparison.Ordinal))
                        .All(s => !s.Result.Passed && s.Result.Score == 0)
                    ? 0
                    : 1;
            }
            var baseline = EvalReports.LoadBaseline(args[6]);
            var prompts =
                selection.Versions.Count == 0 ? null : selection.Create(selection.Versions[0]);
            var runner = new EvalRunner(router, c => new GoldenFixtureRunner(c), prompts: prompts);
            var results = new List<EvalResult>();
            foreach (var c in cases)
                results.Add(
                    await runner.RunAsync(
                        c,
                        prompts is null ? "fixture-v1" : $"executor/run.v{selection.Versions[0]}",
                        CancellationToken.None
                    )
                );
            EvalReports.Write(args[4], results);
            var ok = EvalReports.MeetsBaseline(results, baseline);
            Console.WriteLine(
                $"Eval smoke: {results.Count} cases, {results.Count(r => r.Passed)} pass; baseline {(ok ? "PASS" : "FAIL")}"
            );
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Eval smoke failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private sealed class NoChangeRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            Task.FromResult(new AiCliResult(0, "", "", false, TimeSpan.Zero, false));
    }

    private sealed class OfflineTriage : IComplexityTriage
    {
        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult<TriageResult?>(null);
    }
}
