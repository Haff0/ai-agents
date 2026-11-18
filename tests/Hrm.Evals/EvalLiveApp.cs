using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ConnectAI.Cli.Usage;
using ConnectAI.DependencyInjection;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Cost;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Evaluation;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Hrm.Infrastructure.Routing;
using Hrm.Infrastructure.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Evals;

public static class EvalLiveApp
{
    public static IReadOnlyList<IUsageParser> UsageParsers() =>
        new IUsageParser[]
        {
            new CliUsageParserAdapter(new ClaudeUsageParser()),
            new CliUsageParserAdapter(new CodexUsageParser()),
            new CliUsageParserAdapter(new GeminiUsageParser()),
            new EvalJudgeUsageParser(),
        };

    public static async Task<int> RunAsync(
        string configPath,
        string caseRoot,
        string output,
        CancellationToken ct,
        EvalPromptSelection? promptSelection = null
    )
    {
        var config = EvalLiveConfiguration.Load(configPath);
        promptSelection ??= new EvalPromptSelection(Array.Empty<int>(), null);
        if (promptSelection.Versions.Count > 0)
            config.Variants = config
                .Variants.SelectMany(v =>
                    promptSelection.Versions.Select(version =>
                        v with
                        {
                            Name =
                                promptSelection.Versions.Count == 1
                                    ? v.Name
                                    : $"{v.Name}-v{version}",
                            TemplateVersion = version,
                            PromptVersion = $"executor/run.v{version}",
                        }
                    )
                )
                .ToList();
        if (
            config.Variants.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count()
            != config.Variants.Count
        )
            throw new FormatException("Duplicate expanded variant name.");
        if (
            config.Baseline is not null
            && !config.Variants.Any(v => v.Name == config.BaselineVariant)
        )
            throw new FormatException(
                "Select an expanded baseline variant, or compare versions without a baseline override."
            );
        var cases = EvalCaseLoader.LoadAll(caseRoot);
        if (config.CaseIds.Count > 0)
        {
            if (
                config.CaseIds.Distinct().Count() != config.CaseIds.Count
                || config.CaseIds.Any(id => !cases.Any(c => c.Id == id))
            )
                throw new FormatException("Unknown/duplicate case selection.");
            cases = cases
                .Where(c => config.CaseIds.Contains(c.Id, StringComparer.Ordinal))
                .ToArray();
        }
        if (
            (long)cases.Count * config.Variants.Count * config.Repetitions
            > EvalComparison.MaximumRuns
        )
            throw new FormatException("Experiment exceeds 200 runs.");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAiCli(new ConfigurationBuilder().Build());
        services.Configure<AiCliOptions>(o =>
        {
            o.Providers = config.AiCli.Providers;
            o.MaxOutputBytes = config.AiCli.MaxOutputBytes;
        });
        using var provider = services.BuildServiceProvider();
        var cliRunner = provider.GetRequiredService<IAiCliRunner>();
        var parsers = UsageParsers();
        var calculator = new CostCalculator(
            Options.Create(config.Pricing),
            Options.Create(config.Cost)
        );
        var budget = new EvalBudget(config.MaxUsd, config.MaxCalls, calculator, parsers);
        var validator = new RunResultValidator(Options.Create(new WorkspaceOptions()));
        using var judgeClient = new HttpClient();
        IEvalJudge? judge = null;
        if (config.Judge is not null)
        {
            var key = Environment.GetEnvironmentVariable(config.Judge.ApiKeyEnv);
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("Missing judge credential binding.");
            judge = new RubricJudgeGrader(
                config.Judge,
                new HttpEvalJudgeRunner(judgeClient, config.Judge, key),
                budget,
                calculator
            );
        }
        var repositoryRoot = EvalSourceFingerprint.FindRoot(Directory.GetCurrentDirectory());
        EvalTriageMeter? triageMeter = config.Triage is null
            ? null
            : new(cliRunner, budget, calculator, parsers);
        var promptSources = new List<object>();
        var variants = config
            .Variants.Select(v =>
            {
                var routing = new RoutingOptions();
                foreach (var tier in routing.Tiers.Values)
                {
                    tier.Cli = v.Cli;
                    tier.Model = v.Model;
                    tier.TimeoutMinutes = config.TimeoutMinutes;
                }
                if (config.Triage is { } t)
                {
                    routing.Tiers[ModelTier.T0].Cli = t.Cli;
                    routing.Tiers[ModelTier.T0].Model = t.Model;
                    routing.TriageTimeoutSeconds = t.TimeoutSeconds;
                }
                var opts = Options.Create(routing);
                // Rules remain production rules; explicit tier controls are labeled experiment inputs.
                IComplexityTriage triage = triageMeter is null
                    ? new ControlledTriage(v.TriageTier)
                    : new LlmComplexityTriage(new CliTriageModel(triageMeter, opts), opts);
                var router = new ModelRouter(triage, new RuleBasedGuard(opts), opts);
                var files = v
                    .PromptFiles.Concat(
                        v.PromptFile is null ? Array.Empty<string>() : new[] { v.PromptFile }
                    )
                    .ToArray();
                var prefix = v.PromptPrefix;
                foreach (var file in files)
                {
                    var path = Path.IsPathRooted(file) ? file : Path.Combine(repositoryRoot, file);
                    var text = File.ReadAllText(path);
                    prefix += "\n" + text;
                    promptSources.Add(
                        new
                        {
                            Variant = v.Name,
                            Path = Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/'),
                            Hash = Hash(text),
                        }
                    );
                }
                var prompts = v.TemplateVersion is { } version
                    ? promptSelection.Create(version)
                    : null;
                if (prompts is not null)
                {
                    var template = prompts.Get("executor");
                    var path = Path.Combine(
                        promptSelection.Path ?? Path.Combine(repositoryRoot, "prompts"),
                        template.Id + $".v{template.Version}.md"
                    );
                    promptSources.Add(
                        new
                        {
                            Variant = v.Name,
                            Path = Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/'),
                            Hash = Hash(template.Body),
                        }
                    );
                }
                return new EvalVariant(
                    v.Name,
                    prompts is null
                        ? v.PromptVersion
                        : $"executor/run.v{prompts.Get("executor").Version}",
                    router,
                    _ => cliRunner
                )
                {
                    PromptPrefix = prefix,
                    TriageMeter = triageMeter,
                    Prompts = prompts,
                };
            })
            .ToArray();
        var baseline = config.Baseline is null ? null : EvalReports.LoadBaseline(config.Baseline);
        var experimentId = Guid.NewGuid();
        var tenantId = Environment.GetEnvironmentVariable("HRM_EVAL_TENANT_ID")
            is { Length: > 0 } tenant
            ? Guid.Parse(tenant)
            : DefaultIds.TenantId;
        await using var db = config.StoreDatabase ? CreateDatabase(tenantId) : null;
        var store = db is null ? null : new EfEvaluationHistoryStore(db);
        var manifest = new
        {
            SourceFingerprint = EvalSourceFingerprint.Compute(repositoryRoot),
            PromptSources = promptSources,
            Cases = cases
                .Select(c => new
                {
                    c.Id,
                    ExpectedTier = c.ExpectedTier.ToString(),
                    c.Difficulty,
                    Hash = CaseHash(c),
                })
                .ToArray(),
            Variants = variants
                .Select(v => new
                {
                    v.Name,
                    v.PromptVersion,
                    PromptTemplateId = v.Prompts?.Get("executor").Id,
                    PromptTemplateVersion = v.Prompts?.Get("executor").Version,
                    PromptHash = Hash(v.PromptPrefix),
                })
                .ToArray(),
            config.Repetitions,
            config.TimeoutMinutes,
            Judge = config.Judge is null
                ? null
                : new
                {
                    config.Judge.Model,
                    config.Judge.Repetitions,
                    config.Judge.MinimumScore,
                    config.Judge.MaxOutputTokens,
                    RubricJudgeGrader.RubricVersion,
                    RubricHash = Hash(RubricJudgeGrader.Rubric),
                },
            RoutingMode = config.Triage is null
                ? "production-rules-with-offline-or-controlled-triage"
                : "production-rules-with-live-cli-triage",
        };
        var state = "running";
        IReadOnlyList<EvalSample> samples = Array.Empty<EvalSample>();
        async Task Save(IReadOnlyList<EvalSample> current)
        {
            samples = current.ToArray();
            Directory.CreateDirectory(output);
            EvalComparison.Write(output, samples, isFixture: false);
            EvalEvidence.WriteRouting(
                output,
                samples,
                cases.ToDictionary(c => c.Id, c => c.ExpectedTier),
                isFixture: false,
                completed: state == "completed"
            );
            var report = JsonSerializer.Serialize(
                new
                {
                    SchemaVersion = 1,
                    ExperimentId = experimentId,
                    State = state,
                    IsFixture = false,
                    Manifest = manifest,
                    Budget = budget.Snapshot,
                    Samples = samples,
                    Summary = EvalComparison.Summarize(samples),
                },
                new JsonSerializerOptions { WriteIndented = true }
            );
            var history = Path.Combine(output, "history", experimentId.ToString("N"));
            Directory.CreateDirectory(history);
            var path = Path.Combine(history, "experiment.json");
            await File.WriteAllTextAsync(path + ".tmp", report, CancellationToken.None);
            File.Move(path + ".tmp", path, overwrite: true);
            if (store is not null)
                await store.SaveAsync(
                    experimentId,
                    tenantId,
                    false,
                    state,
                    report,
                    CancellationToken.None
                );
        }
        await Save(samples); // Fail before any paid call if database history is required but unavailable.
        try
        {
            await EvalComparison.RunAsync(
                cases,
                variants,
                config.Repetitions,
                ct,
                parsers,
                calculator,
                budget,
                validator,
                Save,
                judge
            );
            state = budget.Snapshot.StopReason is null ? "completed" : "stopped";
        }
        catch (EvalBudgetException)
        {
            state = "stopped";
        }
        catch (OperationCanceledException)
        {
            state = "cancelled";
        }
        catch
        {
            state = "stopped";
            throw;
        }
        finally
        {
            await Save(samples);
        }
        var passed =
            state == "completed"
            && samples.Count == cases.Count * variants.Length * config.Repetitions
            && samples.All(s => s.Result.Passed)
            && (
                baseline is null
                || EvalComparison.MeetsBaseline(
                    EvalComparison.Summarize(samples),
                    baseline,
                    config.BaselineVariant!
                )
            );
        Console.WriteLine(
            $"Live eval: {samples.Count} runs, {samples.Count(s => s.Result.Passed)} pass; state {state}; accounted USD {budget.Snapshot.AccountedUsd:0.######}."
        );
        return passed ? 0 : 1;
    }

    public static string CaseHash(EvalCase c)
    {
        var files = Directory
            .EnumerateFiles(c.DirectoryPath, "*", SearchOption.AllDirectories)
            .Where(p =>
                !Path.GetRelativePath(c.DirectoryPath, p)
                    .Split(Path.DirectorySeparatorChar)
                    .Any(segment => segment is "bin" or "obj" or ".git" or "__pycache__")
            )
            .OrderBy(p => Path.GetRelativePath(c.DirectoryPath, p), StringComparer.Ordinal);
        return Hash(
            string.Join(
                "\n",
                files.Select(p =>
                    Path.GetRelativePath(c.DirectoryPath, p).Replace('\\', '/')
                    + ":"
                    + Hash(File.ReadAllText(p))
                )
            )
        );
    }

    public static string Hash(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private static AppDbContext CreateDatabase(Guid tenantId)
    {
        var connection = Environment.GetEnvironmentVariable(
            AppDbContextFactory.ConnectionStringEnv
        );
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException(
                "Database history needs ConnectionStrings__Default."
            );
        var tenant = new AmbientTenantContext();
        tenant.SetTenant(tenantId);
        var tenancy = new TenancyOptions();
        tenancy.RowLevelSecurity.Enabled = true;
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connection)
            .AddInterceptors(new TenantSessionInterceptor(tenant, Options.Create(tenancy)))
            .Options;
        return new AppDbContext(options, tenant);
    }

    private sealed class ControlledTriage(ModelTier? tier) : IComplexityTriage
    {
        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult(
                tier is null
                    ? null
                    : new TriageResult(
                        (int)tier.Value,
                        tier.Value,
                        "experiment-control",
                        false,
                        1,
                        new[] { "Configured eval tier control" }
                    )
            );
    }
}
