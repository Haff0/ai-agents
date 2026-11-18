namespace Hrm.Application.Abstractions.Routing;

public sealed class TierOptions
{
    public string Cli { get; set; } = "claude";
    public string Model { get; set; } = string.Empty;
    public int TimeoutMinutes { get; set; } = 15;
}

public sealed class RoutingOptions
{
    public const string SectionName = "Routing";

    public Dictionary<ModelTier, TierOptions> Tiers { get; set; } =
        new()
        {
            [ModelTier.T0] = new()
            {
                Cli = "claude",
                Model = "claude-haiku-5-5",
                TimeoutMinutes = 5,
            },
            [ModelTier.T1] = new()
            {
                Cli = "claude",
                Model = "claude-haiku-5-5",
                TimeoutMinutes = 5,
            },
            [ModelTier.T2] = new()
            {
                Cli = "claude",
                Model = "claude-sonnet-5-5",
                TimeoutMinutes = 15,
            },
            [ModelTier.T3] = new()
            {
                Cli = "claude",
                Model = "claude-opus-5-5",
                TimeoutMinutes = 30,
            },
            [ModelTier.T4] = new()
            {
                Cli = "claude",
                Model = "claude-fable-5-1",
                TimeoutMinutes = 45,
            },
        };

    public int TriageTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// Optional <c>AiConnections</c> name used for triage instead of the T0 tier CLI (plan 041), so triage can use an HTTP API.
    /// Empty = unchanged behavior (T0 CLI through the cost ledger).
    /// </summary>
    public string? TriageConnection { get; set; }

    /// <summary>Thời gian giữ kết quả triage theo hash (tiêu đề, mô tả, file). 0 = tắt cache.</summary>
    public int TriageCacheMinutes { get; set; } = 60;

    public int TriageCacheMaxEntries { get; set; } = 500;
    public double LowConfidenceThreshold { get; set; } = 0.6;
    public int MaxScopeFilesBeforeBump { get; set; } = 10;
    public int MaxProjectsBeforeBump { get; set; } = 2;

    public List<string> SensitivePatterns { get; set; } =
        new()
        {
            "auth",
            "secret",
            "migration",
            "payment",
            ".github",
            "docker-compose",
            "dockerfile",
            "appsettings",
            "credential",
            "password",
            "token",
            "login",
            "oauth",
            "jwt",
            "permission",
            "apikey",
            "api key",
            "api_key",
            "encrypt",
            "crypto",
            "ci/cd",
        };
}
