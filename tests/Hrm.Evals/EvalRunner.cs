using System.Diagnostics;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Infrastructure.Validation;

namespace Hrm.Evals;

public sealed record EvalGrades(bool BuildTest, bool Scope, bool Patch, bool Expected)
{
    public int Score =>
        (BuildTest ? 25 : 0) + (Scope ? 25 : 0) + (Patch ? 25 : 0) + (Expected ? 25 : 0);
    public bool Passed => BuildTest && Scope && Patch && Expected;
}

public sealed record EvalResult(
    string CaseId,
    string Cli,
    string Model,
    string Tier,
    string PromptVersion,
    bool Passed,
    int Score,
    long DurationMs,
    long? InputTokens,
    long? OutputTokens,
    decimal? CostUsd,
    int Attempts,
    EvalGrades Grades,
    string? Error
)
{
    public string? PromptTemplateId { get; init; }
    public int? PromptTemplateVersion { get; init; }
    public bool? ContractPassed { get; init; }
    public string? CostSource { get; init; }
    public int? ExitCode { get; init; }
    public bool TimedOut { get; init; }
    public EvalJudgeResult? Judge { get; init; }
    public EvalStageUsage? Triage { get; init; }
    public decimal? TotalCostUsd =>
        CostUsd + (Judge is null ? 0m : Judge.CostUsd) + (Triage is null ? 0m : Triage.CostUsd);
    public long TotalDurationMs =>
        DurationMs + (Triage?.DurationMs ?? 0) + (Judge?.DurationMs ?? 0);
    public long? TotalInputTokens =>
        InputTokens
        + (Judge is null ? 0 : Judge.InputTokens)
        + (Triage is null ? 0 : Triage.InputTokens);
    public long? TotalOutputTokens =>
        OutputTokens
        + (Judge is null ? 0 : Judge.OutputTokens)
        + (Triage is null ? 0 : Triage.OutputTokens);
}

public sealed class EvalRunner
{
    private readonly IModelRouter _router;
    private readonly Func<EvalCase, IAiCliRunner> _runnerFactory;
    private readonly IReadOnlyDictionary<string, IUsageParser> _usageParsers;
    private readonly ICostCalculator? _costCalculator;
    private readonly EvalBudget? _budget;
    private readonly IRunResultValidator? _validator;
    private readonly string _promptPrefix;
    private readonly IEvalJudge? _judge;
    private readonly EvalTriageMeter? _triageMeter;
    private readonly IAgentPrompts? _prompts;

    public EvalRunner(
        IModelRouter router,
        Func<EvalCase, IAiCliRunner> runnerFactory,
        IEnumerable<IUsageParser>? usageParsers = null,
        ICostCalculator? costCalculator = null,
        EvalBudget? budget = null,
        IRunResultValidator? validator = null,
        string promptPrefix = "",
        IEvalJudge? judge = null,
        EvalTriageMeter? triageMeter = null,
        IAgentPrompts? prompts = null
    )
    {
        _router = router;
        _runnerFactory = runnerFactory;
        _usageParsers = (usageParsers ?? Array.Empty<IUsageParser>()).ToDictionary(
            x => x.Cli,
            StringComparer.OrdinalIgnoreCase
        );
        _costCalculator = costCalculator;
        _budget = budget;
        _validator = validator;
        _promptPrefix = promptPrefix;
        _judge = judge;
        _triageMeter = triageMeter;
        _prompts = prompts;
    }

    public async Task<EvalResult> RunAsync(
        EvalCase testCase,
        string promptVersion,
        CancellationToken ct
    )
    {
        _triageMeter?.Reset();
        var choice = await _router.RouteAsync(
            new RoutingInput(testCase.Title, testCase.Prompt, testCase.FilesScope),
            ct
        );
        var workspace = Path.Combine(
            Path.GetTempPath(),
            "hrm-eval-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(workspace);
        try
        {
            EvalProcesses.CopyFiles(testCase.RepositoryPath, workspace);
            await EvalProcesses.GitAsync(workspace, ct, "init", "-q");
            await EvalProcesses.GitAsync(workspace, ct, "config", "user.name", "Hrm Eval");
            await EvalProcesses.GitAsync(
                workspace,
                ct,
                "config",
                "user.email",
                "eval@localhost.invalid"
            );
            await EvalProcesses.GitAsync(workspace, ct, "add", "-A");
            await EvalProcesses.GitAsync(
                workspace,
                ct,
                "-c",
                "commit.gpgsign=false",
                "commit",
                "-q",
                "-m",
                "baseline"
            );
            var baseCommit = (
                await EvalProcesses.GitAsync(workspace, ct, "rev-parse", "HEAD")
            ).Trim();
            var contractPrompt = _validator is null
                ? ""
                : EvalOutputContract.Prompt(testCase, choice);

            var templatePrompt = _prompts is null
                ? null
                : RunPromptRenderer.RenderVersioned(
                    _prompts,
                    testCase.Id,
                    testCase.Title,
                    testCase.Prompt,
                    null,
                    WorkRequestModes.Implement,
                    "eval"
                );
            var watch = Stopwatch.StartNew();
            AiCliResult? run = null;
            string? error = null;
            try
            {
                var request = new AiCliRequest(
                    choice.Cli,
                    choice.Model,
                    _promptPrefix
                        + "\n"
                        + (templatePrompt?.Text ?? testCase.Prompt)
                        + contractPrompt
                        + "\nAllowed files: "
                        + string.Join(", ", testCase.FilesScope)
                        + "\nEdit the repository files. Do not change Git metadata or grader files.",
                    workspace,
                    TimeSpan.FromMinutes(Math.Clamp(choice.TimeoutMinutes, 1, 60))
                );
                if (templatePrompt is not null)
                    request = _prompts!.ApplyProfile("executor", templatePrompt, request) with
                    {
                        Prompt = request.Prompt,
                    };
                run = _budget is null
                    ? await _runnerFactory(testCase).RunAsync(request, ct)
                    : await _budget.RunAsync(_runnerFactory(testCase), request, choice.Tier, ct);
            }
            catch (EvalBudgetException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = ex.GetType().Name; // No arbitrary CLI logs or secrets in reports.
            }
            watch.Stop();

            bool? contractPassed = null;
            if (_validator is not null && !EvalGrading.ContainsLink(workspace))
            {
                var validation = await _validator.ValidateAsync(
                    new(workspace, baseCommit, testCase.FilesScope, testCase.Id),
                    ct
                );
                contractPassed = validation.Passed && validation.Result?.Status == "completed";
                if (contractPassed == false)
                    error ??= "OutputContractFailed";
            }
            else if (_validator is not null)
                contractPassed = false;

            var grading = await EvalGrading.GradeAsync(testCase, workspace, baseCommit, ct);
            var grades = grading.Grades;
            error ??= grading.Error;
            var goodRun = run is { ExitCode: 0, TimedOut: false, Truncated: false };
            UsageReport? usage = null;
            if (run is not null && _usageParsers.TryGetValue(choice.Cli, out var parser))
            {
                try
                {
                    usage = parser.Parse(run.Stdout, run.Stderr);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A parser failure must not hide the result of grading.
                    error ??= "UsageParserError";
                }
            }
            var pricedModel = usage?.Model ?? choice.Model;
            var judgement =
                _judge is not null && goodRun && grades.Scope && contractPassed != false
                    ? await _judge.GradeAsync(
                        testCase,
                        choice with
                        {
                            Model = pricedModel,
                        },
                        grading.PatchText,
                        ct
                    )
                    : null;
            decimal? cost = usage?.CostUsd;
            var costSource = cost is not null ? "provider" : null;
            if (_costCalculator?.BillingOf(choice.Cli) == CliBilling.Subscription)
            {
                cost = null;
                costSource = "subscription";
            }
            if (
                cost is null
                && usage is { TotalOnly: false, InputTokens: not null, OutputTokens: not null }
                && _costCalculator is not null
            )
            {
                cost = _costCalculator
                    .Calculate(choice.Cli, pricedModel, usage.InputTokens, usage.OutputTokens)
                    .CostUsd;
                if (cost is not null)
                    costSource = "pricing";
            }

            return new EvalResult(
                testCase.Id,
                choice.Cli,
                pricedModel,
                choice.Tier.ToString(),
                promptVersion,
                goodRun && grades.Passed && contractPassed != false && judgement?.Passed != false,
                goodRun && grading.HasChanges ? grades.Score : 0,
                (long)watch.Elapsed.TotalMilliseconds,
                usage?.InputTokens,
                usage?.OutputTokens,
                cost,
                1,
                grades,
                error
            )
            {
                PromptTemplateId = templatePrompt?.TemplateId,
                PromptTemplateVersion = templatePrompt?.TemplateVersion,
                ContractPassed = contractPassed,
                CostSource = costSource,
                ExitCode = run?.ExitCode,
                TimedOut = run?.TimedOut ?? false,
                Judge = judgement,
                Triage = _triageMeter?.Current,
            };
        }
        finally
        {
            TryDeleteWorkspace(workspace);
        }
    }

    private static Task<bool> RunCheckScriptAsync(
        string workspace,
        string scriptPath,
        CancellationToken ct
    )
    {
        var script = File.ReadAllText(scriptPath);
        foreach (var line in script.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            ct.ThrowIfCancellationRequested();
            var trimmed = line.Trim();
            if (
                trimmed.Length == 0
                || trimmed.StartsWith("#!", StringComparison.Ordinal)
                || trimmed.StartsWith("set ", StringComparison.Ordinal)
            )
                continue;

            var prefix = "test \"$(cat ";
            if (!trimmed.StartsWith(prefix, StringComparison.Ordinal))
                return Task.FromResult(false);

            var remainder = trimmed.Substring(prefix.Length);
            var separator = remainder.IndexOf(")\" = \"", StringComparison.Ordinal);
            if (separator < 0)
                return Task.FromResult(false);

            var path = remainder.Substring(0, separator).Trim();
            var expected = remainder.Substring(separator + 6);
            expected = expected.Substring(0, expected.Length - 1);

            var target = Path.Combine(workspace, path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(target))
                return Task.FromResult(false);

            var actual = File.ReadAllText(target)
                .Replace("\r\n", "\n")
                .Replace("\r", "\n")
                .TrimEnd('\n');
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                return Task.FromResult(false);
        }

        return Task.FromResult(true);
    }

    private static void TryDeleteWorkspace(string workspace)
    {
        if (!Directory.Exists(workspace))
            return;

        try
        {
            foreach (
                var file in Directory.EnumerateFiles(workspace, "*", SearchOption.AllDirectories)
            )
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            Directory.Delete(workspace, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class GoldenFixtureRunner : IAiCliRunner
{
    private readonly EvalCase _case;

    // Fake-only reference answer is kept OUTSIDE of the initial repo/ workspace.
    public GoldenFixtureRunner(EvalCase testCase) => _case = testCase;

    public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EvalProcesses.CopyFiles(_case.ReferencePath, request.WorkDir);
        return Task.FromResult(new AiCliResult(0, "", "", false, TimeSpan.Zero, false));
    }
}
