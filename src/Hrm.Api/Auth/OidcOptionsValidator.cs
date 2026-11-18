using Microsoft.Extensions.Options;

namespace Hrm.Api.Auth;

/// <summary>Chặn cấu hình OIDC không an toàn trước khi API nhận request.</summary>
public sealed class OidcOptionsValidator(
    IHostEnvironment environment,
    IOptions<ApiKeyOptions> apiKeys
) : IValidateOptions<OidcOptions>
{
    private static readonly HashSet<string> SupportedAlgorithms = new(StringComparer.Ordinal)
    {
        "RS256",
        "RS384",
        "RS512",
        "PS256",
        "PS384",
        "PS512",
        "ES256",
        "ES384",
        "ES512",
    };

    public ValidateOptionsResult Validate(string? name, OidcOptions options)
    {
        if (!options.Enabled)
            return ValidateOptionsResult.Success;

        var errors = new List<string>();
        if (options.Providers is not { Count: 1 })
            errors.Add("Auth:Oidc:Providers must contain exactly one provider in this phase.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in options.Providers ?? [])
        {
            if (provider is null)
            {
                errors.Add("Auth:Oidc:Providers must not contain null entries.");
                continue;
            }
            ValidateProvider(provider, ids, errors);
        }

        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }

    private void ValidateProvider(
        OidcProviderOptions provider,
        HashSet<string> ids,
        List<string> errors
    )
    {
        if (
            string.IsNullOrWhiteSpace(provider.Id)
            || provider.Id.Length > 64
            || !provider.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        )
            errors.Add("Auth:Oidc provider Id must be 1..64 ASCII letters, digits, '-' or '_'.");
        else if (!ids.Add(provider.Id))
            errors.Add("Auth:Oidc provider Id values must be unique.");

        if (!ValidAuthority(provider.Authority))
            errors.Add(
                "Auth:Oidc Authority requires HTTPS; Development permits HTTP only on loopback, without credentials, query or fragment."
            );

        if (string.IsNullOrWhiteSpace(provider.Audience))
            errors.Add("Auth:Oidc provider Audience is required.");
        if (provider.ClockSkewSeconds is < 0 or > 120)
            errors.Add("Auth:Oidc ClockSkewSeconds must be between 0 and 120.");
        if (
            provider.AllowedAlgorithms is not { Length: > 0 }
            || provider.AllowedAlgorithms.Any(a => !SupportedAlgorithms.Contains(a))
        )
            errors.Add(
                "Auth:Oidc AllowedAlgorithms must contain only supported asymmetric RS/PS/ES algorithms; none and HS algorithms are forbidden."
            );

        if (!ValidTenant(provider.Tenant))
            errors.Add(
                "Auth:Oidc Tenant requires Claim mode with a claim name or Fixed mode with a non-empty tenant GUID."
            );

        if (provider.ScopeMappings is null)
            errors.Add("Auth:Oidc ScopeMappings must be a list; an empty list grants no access.");
        foreach (var mapping in provider.ScopeMappings ?? [])
        {
            if (!ValidScopeMapping(mapping))
                errors.Add(
                    "Auth:Oidc ScopeMappings require a claim/value and known internal scopes; scope/scp values must be single tokens."
                );
        }

        if (
            !string.IsNullOrWhiteSpace(provider.Id)
            && (apiKeys.Value.ApiKeys ?? []).Any(key =>
                OidcClaimMapper.IsReservedApiKeyName(key.Name, provider.Id)
            )
        )
            errors.Add("Auth:ApiKeys contains a name in a reserved OIDC provider namespace.");
    }

    /// <summary>HTTPS không kèm credential/query/fragment; riêng Development cho phép HTTP trên loopback.</summary>
    private bool ValidAuthority(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var authority)
        && authority.UserInfo.Length == 0
        && authority.Query.Length == 0
        && authority.Fragment.Length == 0
        && (
            authority.Scheme == Uri.UriSchemeHttps
            || (
                environment.IsDevelopment()
                && authority.Scheme == Uri.UriSchemeHttp
                && authority.IsLoopback
            )
        );

    private static bool ValidTenant(OidcTenantOptions? tenant) =>
        tenant is not null
        && tenant.Mode switch
        {
            "Claim" => ValidClaimType(tenant.Claim),
            "Fixed" => tenant.TenantId is { } id && id != Guid.Empty,
            _ => false,
        };

    private static bool ValidScopeMapping(OidcScopeMappingOptions? mapping) =>
        mapping is not null
        && ValidClaimType(mapping.Claim)
        && OidcClaimMapper.SafeText(mapping.Value, 256)
        && !(
            OidcClaimMapper.IsSpaceDelimitedClaim(mapping.Claim)
            && mapping.Value.Any(char.IsWhiteSpace)
        )
        && mapping.Scopes is { Length: > 0 }
        && !mapping.Scopes.Any(s => !OidcClaimMapper.IsKnownScope(s));

    private static bool ValidClaimType(string? type) =>
        OidcClaimMapper.SafeText(type, 256) && !type!.Any(char.IsWhiteSpace);
}
