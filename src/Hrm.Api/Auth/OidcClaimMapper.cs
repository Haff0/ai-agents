using System.Security.Claims;

namespace Hrm.Api.Auth;

/// <summary>Chỉ dùng sau JWT validation; phát principal mới, không giữ raw claim hoặc token.</summary>
public sealed class OidcClaimMapper
{
    public const string DisplayNameClaim = "display_name";
    public const int MaximumSubjectLength = 200;

    public ClaimsPrincipal Map(
        ClaimsPrincipal? external,
        OidcProviderOptions provider,
        string authenticationType
    )
    {
        if (external?.Identity?.IsAuthenticated != true)
            return new ClaimsPrincipal(new ClaimsIdentity());
        var unmapped = new ClaimsPrincipal(new ClaimsIdentity([], authenticationType));

        if (SubjectId(external, provider) is not { } subjectId)
            return unmapped;
        if (ResolveTenant(external, provider) is not { } tenantId)
            return unmapped;
        if (MatchScopes(external, provider) is not { Count: > 0 } scopes)
            return unmapped;

        var displayName = SingleStringValue(external, "name");
        return new ClaimsPrincipal(
            new ClaimsIdentity(
                BuildClaims(subjectId, tenantId, scopes, displayName),
                authenticationType
            )
        );
    }

    /// <summary><c>provider:sub</c> khi cả subject và provider id đều an toàn và đủ ngắn; ngược lại null.</summary>
    private static string? SubjectId(ClaimsPrincipal external, OidcProviderOptions provider)
    {
        var subject = SingleStringValue(external, "sub");
        if (
            !SafeText(subject, MaximumSubjectLength)
            || !SafeText(provider.Id, 64)
            || provider.Id.Contains(':')
        )
            return null;
        var subjectId = provider.Id + ":" + subject;
        return subjectId.Length > MaximumSubjectLength ? null : subjectId;
    }

    /// <summary>Tenant cố định theo cấu hình hoặc đọc từ claim (phải là GUID khác rỗng); null nếu không xác định được.</summary>
    private static Guid? ResolveTenant(ClaimsPrincipal external, OidcProviderOptions provider)
    {
        if (provider.Tenant?.Mode == "Fixed")
            return provider.Tenant.TenantId is { } fixedTenant && fixedTenant != Guid.Empty
                ? fixedTenant
                : null;
        if (provider.Tenant?.Mode != "Claim")
            return null;
        var tenant = SingleStringValue(external, provider.Tenant.Claim);
        return
            SafeText(tenant, 64)
            && Guid.TryParse(tenant, out var tenantId)
            && tenantId != Guid.Empty
            ? tenantId
            : null;
    }

    /// <summary>Hợp các scope nội bộ của mọi mapping khớp claim; null nếu có mapping không hợp lệ.</summary>
    private static HashSet<string>? MatchScopes(
        ClaimsPrincipal external,
        OidcProviderOptions provider
    )
    {
        var scopes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mapping in provider.ScopeMappings ?? [])
        {
            if (
                mapping is null
                || mapping.Scopes is null
                || mapping.Scopes.Any(s => !IsKnownScope(s))
            )
                return null;
            var matches = external
                .Claims.Where(claim =>
                    string.Equals(claim.Type, mapping.Claim, StringComparison.Ordinal)
                )
                .Any(claim =>
                    claim.ValueType == ClaimValueTypes.String
                    && (
                        IsSpaceDelimitedClaim(mapping.Claim)
                            ? claim
                                .Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                                .Contains(mapping.Value, StringComparer.Ordinal)
                            : string.Equals(claim.Value, mapping.Value, StringComparison.Ordinal)
                    )
                );
            if (matches)
                scopes.UnionWith(mapping.Scopes);
        }
        return scopes;
    }

    private static List<Claim> BuildClaims(
        string subjectId,
        Guid tenantId,
        HashSet<string> scopes,
        string? displayName
    )
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, subjectId),
            new(ApiKeyAuthenticationHandler.TenantClaim, tenantId.ToString("D")),
        };
        claims.AddRange(
            scopes
                .OrderBy(s => s, StringComparer.Ordinal)
                .Select(s => new Claim(ApiKeyAuthenticationHandler.ScopeClaim, s))
        );
        if (SafeText(displayName, MaximumSubjectLength))
            claims.Add(new Claim(DisplayNameClaim, displayName!));
        return claims;
    }

    public static bool IsKnownScope(string? scope) =>
        scope
            is Scopes.Admin
                or Scopes.MetricsRead
                or Scopes.WorkRead
                or Scopes.WorkWrite
                or Scopes.WorkApprove
                or Scopes.SearchRead
                or Scopes.ProjectRead
                or Scopes.ProjectWrite
                or Scopes.NotificationRead
                or Scopes.NotificationWrite;

    public static bool IsReservedApiKeyName(string? name, string providerId) =>
        name?.StartsWith(providerId + ":", StringComparison.OrdinalIgnoreCase) == true;

    internal static bool IsSpaceDelimitedClaim(string claim) => claim is "scope" or "scp";

    internal static bool SafeText(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximumLength
        && !char.IsWhiteSpace(value[0])
        && !char.IsWhiteSpace(value[^1])
        && !value.Any(char.IsControl);

    private static string? SingleStringValue(ClaimsPrincipal principal, string type)
    {
        var claims = principal
            .Claims.Where(c => string.Equals(c.Type, type, StringComparison.Ordinal))
            .ToArray();
        if (claims.Length == 0 || claims.Any(c => c.ValueType != ClaimValueTypes.String))
            return null;
        var values = claims.Select(c => c.Value).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return values.Length == 1 ? values[0] : null;
    }
}
