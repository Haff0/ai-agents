using System.Text.Json;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Domain.Cost;

namespace Hrm.Evals;

public sealed record LiveVariantConfig(string Name, string Cli, string Model, string PromptVersion)
{
    public int? TemplateVersion { get; init; }
    public string PromptPrefix { get; init; } = "";
    public string? PromptFile { get; init; }
    public List<string> PromptFiles { get; init; } = new();
    public ModelTier? TriageTier { get; init; }
}

public sealed class EvalLiveConfiguration
{
    public decimal MaxUsd { get; set; }
    public int MaxCalls { get; set; } = 100;
    public int Repetitions { get; set; } = 1;
    public int TimeoutMinutes { get; set; } = 5;
    public string? Baseline { get; set; }
    public string? BaselineVariant { get; set; }
    public bool StoreDatabase { get; set; }
    public EvalJudgeConfiguration? Judge { get; set; }
    public EvalTriageConfiguration? Triage { get; set; }
    public List<string> CaseIds { get; set; } = new();
    public List<LiveVariantConfig> Variants { get; set; } = new();
    public AiCliOptions AiCli { get; set; } = new();
    public PricingOptions Pricing { get; set; } = new();
    public CostOptions Cost { get; set; } = new();

    public static EvalLiveConfiguration Load(string path)
    {
        var config =
            JsonSerializer.Deserialize<EvalLiveConfiguration>(
                File.ReadAllText(path),
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
                }
            ) ?? throw new FormatException("Missing experiment config.");
        if (
            config.MaxUsd <= 0
            || config.MaxCalls is < 1 or > 1000
            || config.Repetitions is < 1 or > 5
            || config.TimeoutMinutes is < 1 or > 60
            || config.Variants.Count == 0
            || config.Variants.Any(v =>
                string.IsNullOrWhiteSpace(v.Name)
                || (
                    string.IsNullOrWhiteSpace(v.Model)
                    || v.Model.StartsWith("REPLACE_WITH_", StringComparison.Ordinal)
                )
                || v.TemplateVersion is < 1
                || string.IsNullOrWhiteSpace(v.PromptVersion)
                || !config.AiCli.Providers.ContainsKey(v.Cli)
                || (v.TriageTier.HasValue && !Enum.IsDefined(v.TriageTier.Value))
            )
            || config.Variants.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count()
                != config.Variants.Count
            || (
                config.Baseline is not null
                && !config.Variants.Any(v => v.Name == config.BaselineVariant)
            )
        )
            throw new FormatException(
                "Invalid live eval configuration or missing budget/provider/baseline variant."
            );
        if (
            config.Triage is { } triage
            && (
                string.IsNullOrWhiteSpace(triage.Model)
                || triage.Model.StartsWith("REPLACE_WITH_", StringComparison.Ordinal)
                || !config.AiCli.Providers.ContainsKey(triage.Cli)
                || triage.TimeoutSeconds is < 1 or > 30
                || config.Variants.Any(v => v.TriageTier.HasValue)
            )
        )
            throw new FormatException(
                "Invalid live triage configuration or conflict with controlled tier."
            );
        config.Judge?.Validate(config.Variants.Select(v => v.Model));
        return config;
    }
}
