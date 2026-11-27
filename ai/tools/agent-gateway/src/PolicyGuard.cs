using System.Text.RegularExpressions;

namespace AgentGateway;

public sealed record PolicyContext(
    PolicyOptions Options,
    Sensitivity Declared,
    Sensitivity Effective
)
{
    public bool EscalatedBySecretScan => Effective != Declared;
}

/// <summary>Decides, before any provider is called, which connections may receive a request.</summary>
public static class PolicyGuard
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex[] SecretPatterns = new[]
    {
        @"-----BEGIN [A-Z ]*PRIVATE KEY-----",
        @"\bAKIA[0-9A-Z]{16}\b",
        @"\b(?:ghp|gho|ghu|ghs|github_pat)_[A-Za-z0-9_]{20,}",
        @"\bsk-[A-Za-z0-9_-]{20,}",
        @"\bxox[baprs]-[A-Za-z0-9-]{10,}",
        @"\bAIza[0-9A-Za-z_-]{30,}",
        @"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}",
        @"(?i)\b(?:api[_-]?key|secret|token|passw(?:or)?d|pwd|connection[_-]?string)\b\s*[:=]\s*[""']?[^\s""']{8,}",
    }
        .Select(pattern => new Regex(pattern, RegexOptions.None, MatchTimeout))
        .ToArray();

    /// <summary>A prompt that looks like it carries a credential is treated as Secret whatever the caller said.</summary>
    public static PolicyContext Context(
        PolicyOptions options,
        Sensitivity declared,
        string prompt
    ) => new(options, declared, ContainsSecret(prompt) ? Sensitivity.Secret : declared);

    public static string? PromptTooLong(string prompt, PolicyOptions options) =>
        options.MaxPromptChars > 0 && prompt.Length > options.MaxPromptChars
            ? $"Prompt has {prompt.Length} characters; the limit is {options.MaxPromptChars}."
            : null;

    /// <summary>Returns why the step must not be used for this request, or null when it may be.</summary>
    public static string? Deny(
        StepOptions step,
        PolicyContext context,
        GatewayState state,
        DateTime nowUtc
    )
    {
        var rule =
            context.Options.Connections.GetValueOrDefault(step.Connection)
            ?? new ConnectionPolicy();
        if (rule.MaxSensitivity < context.Effective)
            return $"policy: {step.Connection} accepts up to {rule.MaxSensitivity}, the request is {context.Effective}";

        var lastMinute = state.CallsLastMinute(step.Connection, nowUtc);
        if (rule.PerMinuteCalls > 0 && lastMinute >= rule.PerMinuteCalls)
            return $"policy: rate limit reached ({lastMinute}/{rule.PerMinuteCalls} per minute) for {step.Connection}";

        var used = state.CallsToday(step.Connection, nowUtc);
        return rule.DailyCalls > 0 && used >= rule.DailyCalls
            ? $"policy: daily budget used ({used}/{rule.DailyCalls}) for {step.Connection}"
            : null;
    }

    private static bool ContainsSecret(string prompt)
    {
        try
        {
            return SecretPatterns.Any(pattern => pattern.IsMatch(prompt));
        }
        catch (RegexMatchTimeoutException)
        {
            // Strict reading: a prompt that cannot be scanned in time is not trusted.
            return true;
        }
    }
}
