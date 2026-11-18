using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Hrm.Api.Auth;

public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "ApiKey";
    public const string HeaderName = "X-Api-Key";
    public const string ScopeClaim = "scope";
    public const string TenantClaim = "tenant_id";

    private readonly IOptionsMonitor<ApiKeyOptions> _keys;
    private readonly IOptions<OidcOptions> _oidc;
    private readonly bool _oidcRegistered;

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IOptionsMonitor<ApiKeyOptions> keys,
        IOptions<OidcOptions> oidc,
        IOptions<AuthenticationOptions> authentication
    )
        : base(options, logger, encoder)
    {
        _keys = keys;
        _oidc = oidc;
        _oidcRegistered = authentication.Value.Schemes.Any(scheme =>
            scheme.Name == OidcOptions.SelectorScheme
        );
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (
            !Request.Headers.TryGetValue(HeaderName, out var header)
            || string.IsNullOrWhiteSpace(header)
        )
            return Task.FromResult(AuthenticateResult.NoResult());

        var presented = SHA256.HashData(Encoding.UTF8.GetBytes(header.ToString()));

        ApiKeyEntry? match = null;
        foreach (var entry in _keys.CurrentValue.ApiKeys)
        {
            if (!TryParseHex(entry.KeyHash, out var expected))
                continue;
            // Không break sớm: giữ thời gian xử lý không phụ thuộc vào key nào khớp.
            if (CryptographicOperations.FixedTimeEquals(presented, expected))
                match ??= entry;
        }

        if (match is null)
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));

        // Key options có thể reload; namespace OIDC dùng cùng snapshot đã chốt với Bearer.
        if (
            _oidcRegistered
            && _oidc.Value.Enabled
            && _oidc.Value.Providers.Any(provider =>
                OidcClaimMapper.IsReservedApiKeyName(match.Name, provider.Id)
            )
        )
            return Task.FromResult(
                AuthenticateResult.Fail("API key name uses a reserved OIDC namespace.")
            );

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, match.Name),
            new(
                TenantClaim,
                (match.TenantId ?? Hrm.Domain.Tenancy.DefaultIds.TenantId).ToString("D")
            ),
        };
        claims.AddRange(match.Scopes.Select(s => new Claim(ScopeClaim, s)));

        var identity = new ClaimsIdentity(claims, SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = SchemeName;
        return Task.CompletedTask;
    }

    private static bool TryParseHex(string hex, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 64)
            return false;
        try
        {
            bytes = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
