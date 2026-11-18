using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Providers;

public sealed class ProviderFallbackRouter : IProviderFallbackRouter
{
    private readonly ProviderPolicyRegistry _policies;
    private readonly RoutingOptions _routing;
    private readonly ICliAvailability? _availability;
    private static readonly IReadOnlyDictionary<string, string> Vendors = new Dictionary<
        string,
        string
    >(StringComparer.OrdinalIgnoreCase)
    {
        ["claude"] = "anthropic",
        ["codex"] = "openai",
        ["gemini"] = "google",
        ["amazon-q"] = "amazon",
        ["ollama"] = "local",
    };

    public ProviderFallbackRouter(
        ProviderPolicyRegistry policies,
        IOptions<RoutingOptions> routing,
        IOptions<AiCliOptions> cli,
        ICliAvailability? availability = null
    )
    {
        _policies = policies;
        _routing = routing.Value;
        _availability = availability;
        foreach (var (source, policy) in policies.Policies)
        {
            if (
                Vendors.TryGetValue(source, out var known)
                && policy.Vendor is not null
                && policy.Vendor != known
            )
                throw new InvalidOperationException(
                    $"Provider {source}: built-in vendor identity cannot be overridden."
                );
            foreach (var target in Targets(policy))
            {
                if (
                    !Enum.IsDefined(target.Tier)
                    || string.IsNullOrWhiteSpace(target.Model)
                    || !cli.Value.Providers.ContainsKey(target.Cli)
                    || Vendor(source) is not { } vendor
                    || Vendor(target.Cli) != vendor
                    || !_routing.Tiers.TryGetValue(target.Tier, out var configured)
                    || !string.Equals(
                        configured.Cli,
                        target.Cli,
                        StringComparison.OrdinalIgnoreCase
                    )
                    || configured.Model != target.Model
                )
                    throw new InvalidOperationException(
                        $"Provider {source}: fallback must be configured in Routing:Tiers, use an installed provider and the same vendor."
                    );
            }
        }
    }

    public RoutingDecision? Next(
        RoutingDecision primary,
        RoutingDecision current,
        IReadOnlySet<string> visited
    )
    {
        foreach (var target in Targets(_policies.Get(primary.Cli)))
        {
            if (target.Tier < current.Tier || visited.Contains(Identity(target.Cli, target.Model)))
                continue;
            var policy = current.Policy;
            if (
                target.Tier > (policy?.MaxTier ?? ModelTier.T4)
                || policy?.AllowedClis is { } clis
                    && !clis.Contains(target.Cli, StringComparer.OrdinalIgnoreCase)
                || policy?.AllowedModels is { } models
                    && !models.Contains(target.Model, StringComparer.OrdinalIgnoreCase)
                || _availability is not null && !_availability.IsAvailable(target.Cli)
            )
                continue;
            return new(
                target.Tier,
                RoutingSource.Fallback,
                target.Model,
                target.Cli,
                current
                    .Reasons.Concat(
                        new[]
                        {
                            $"provider fallback {current.Cli}/{current.Model} => {target.Cli}/{target.Model}",
                        }
                    )
                    .ToArray(),
                current.Triage,
                _routing.Tiers[target.Tier].TimeoutMinutes,
                policy
            );
        }
        return null;
    }

    private sealed record Target(ModelTier Tier, string Cli, string Model);

    /// <summary>ConnectAI keeps the tier as a name; an unknown name becomes an undefined tier and is rejected at startup.</summary>
    private static IEnumerable<Target> Targets(ProviderPolicy policy) =>
        policy.Fallback.Select(f => new Target(
            Enum.TryParse<ModelTier>(f.Tier, true, out var tier) ? tier : (ModelTier)(-1),
            f.Cli,
            f.Model
        ));

    private string? Vendor(string cli) =>
        Vendors.GetValueOrDefault(cli) ?? _policies.Get(cli).Vendor;

    public static string Identity(string cli, string model) =>
        cli.ToLowerInvariant() + "\n" + model;
}
