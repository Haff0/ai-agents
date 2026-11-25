using ConnectAI.Abstractions;

namespace AgentGateway;

public sealed record FailureInfo(string Reason, DateTime OpenUntilUtc);

/// <summary>Turns an exception into a circuit cooldown. The reason never carries provider output.</summary>
public static class FailurePolicy
{
    private const int MaxMessageLength = 200;
    private static readonly TimeSpan RateLimitedCooldown = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan OverloadedCooldown = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan QuotaCooldown = TimeSpan.FromHours(1);
    private static readonly TimeSpan AuthCooldown = TimeSpan.FromHours(1);
    private static readonly TimeSpan PermanentCooldown = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan UnknownCooldown = TimeSpan.FromMinutes(5);

    public static FailureInfo Classify(Exception exception, DateTime nowUtc) =>
        exception switch
        {
            AiProviderException provider => FromProvider(provider, nowUtc),
            OperationCanceledException => new FailureInfo("timeout", nowUtc + OverloadedCooldown),
            _ => new FailureInfo(Describe(exception), nowUtc + UnknownCooldown),
        };

    /// <summary>ConnectAI messages for config and start-up errors name the config key, never a secret value.</summary>
    private static string Describe(Exception exception)
    {
        var message = exception.Message.ReplaceLineEndings(" ");
        var shortMessage =
            message.Length > MaxMessageLength ? message[..MaxMessageLength] : message;
        return $"error:{exception.GetType().Name}: {shortMessage}";
    }

    private static FailureInfo FromProvider(AiProviderException provider, DateTime nowUtc)
    {
        var failure = provider.Failure;
        var cooldown = failure.Kind switch
        {
            AiProviderFailureKind.RateLimited => RateLimitedCooldown,
            AiProviderFailureKind.Overloaded => OverloadedCooldown,
            AiProviderFailureKind.QuotaExhausted => QuotaCooldown,
            AiProviderFailureKind.AuthExpired => AuthCooldown,
            AiProviderFailureKind.CircuitOpen => OverloadedCooldown,
            _ => PermanentCooldown,
        };
        var until =
            failure.RetryAfterUtc is { } retryAfter && retryAfter > nowUtc
                ? retryAfter
                : nowUtc + cooldown;
        return new FailureInfo(Label(provider), until);
    }

    private static string Label(AiProviderException provider) =>
        provider.StatusCode is { } status
            ? $"{provider.Failure.Kind} (HTTP {status})"
            : provider.Failure.Kind.ToString();
}
