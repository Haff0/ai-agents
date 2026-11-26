namespace AgentGateway;

public enum Tier
{
    Subscription,
    ApiKey,
    Cheap,
    Free,
}

public enum RoutingStrategy
{
    Priority,
    RoundRobin,
    CostOptimized,
}

/// <summary>How sensitive the content of a request is. A connection may only receive up to its own limit.</summary>
public enum Sensitivity
{
    /// <summary>Safe to publish: public code, generic questions.</summary>
    Public,

    /// <summary>Private project content that is not a credential.</summary>
    Internal,

    /// <summary>Credentials, keys, tokens, personal data. No connection accepts it unless the policy says so.</summary>
    Secret,
}

public sealed class GatewayOptions
{
    public Dictionary<string, ComboOptions> Combos { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public PolicyOptions Policy { get; set; } = new();

    /// <summary>Extra CLI names that reuse a ConnectAI adapter with other environment variables (second accounts).</summary>
    public Dictionary<string, CliAliasOptions> CliAliases { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Empty = per-user default under the local application data folder.</summary>
    public string StateFile { get; set; } = string.Empty;

    /// <summary>Empty = per-user default under the local application data folder.</summary>
    public string UsageLogFile { get; set; } = string.Empty;
}

/// <summary>Rules applied before any provider is called. The strictest reading applies when a value is missing.</summary>
public sealed class PolicyOptions
{
    /// <summary>Used when the caller does not pass <c>--sensitivity</c>.</summary>
    public Sensitivity DefaultSensitivity { get; set; } = Sensitivity.Internal;

    /// <summary>Longer prompts are refused before any call, so a whole repository cannot be sent by accident.</summary>
    public int MaxPromptChars { get; set; } = 20000;

    /// <summary>How long a resolved <c>auto:free</c> model is reused.</summary>
    public int FreeModelCacheHours { get; set; } = 6;

    /// <summary>Model id prefixes tried first when a step uses <c>auto:free</c>.</summary>
    public List<string> FreeModelPreference { get; set; } = new();

    /// <summary>Per connection limits. A connection that is not listed is treated as Public with no daily budget.</summary>
    public Dictionary<string, ConnectionPolicy> Connections { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ConnectionPolicy
{
    /// <summary>Highest sensitivity this connection may receive.</summary>
    public Sensitivity MaxSensitivity { get; set; } = Sensitivity.Public;

    /// <summary>Calls per UTC day across all combos; 0 = no limit. Protects free quotas.</summary>
    public int DailyCalls { get; set; }

    /// <summary>Calls in any rolling 60 seconds; 0 = no limit. For providers that cap requests per minute.</summary>
    public int PerMinuteCalls { get; set; }
}

public sealed class CliAliasOptions
{
    /// <summary>Adapter to reuse: codex, claude or gemini.</summary>
    public string Base { get; set; } = string.Empty;

    /// <summary>Variables set for the child process. <c>~</c> and <c>%VAR%</c> are expanded.</summary>
    public Dictionary<string, string> Env { get; set; } = new();
}

public sealed class ComboOptions
{
    public RoutingStrategy Strategy { get; set; } = RoutingStrategy.Priority;
    public int StepTimeoutSeconds { get; set; } = 180;
    public List<StepOptions> Steps { get; set; } = new();
}

public sealed class StepOptions
{
    public const string AutoFreeModel = "auto:free";

    public string Connection { get; set; } = string.Empty;
    public Tier Tier { get; set; } = Tier.ApiKey;

    /// <summary>Overrides the model of the connection for this step. <c>auto:free</c> picks a zero-price model at run time.</summary>
    public string? Model { get; set; }
}
