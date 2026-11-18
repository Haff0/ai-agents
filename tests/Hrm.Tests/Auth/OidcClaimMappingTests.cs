using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Hrm.Api.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Hrm.Tests.Auth;

public sealed class OidcClaimMappingTests
{
    internal static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private readonly OidcClaimMapper _mapper = new();

    [Fact]
    public void MappingBuildsNewInternalClaimsWithoutTrustingRawApplicationClaims()
    {
        var claims = Claims();
        claims.AddRange([
            new Claim("scope", "admin"),
            new Claim("tenant_id", Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Name, "key-admin"),
            new Claim("name", "Display User"),
            new Claim("email", "unused@example.invalid"),
            new Claim("actor_kind", "service"),
        ]);
        var mapped = Map(claims);
        Assert.Equal("oidc:Opaque:Case", mapped.Identity!.Name);
        Assert.Equal(TenantA.ToString("D"), mapped.FindFirst("tenant_id")!.Value);
        Assert.Equal("Display User", mapped.FindFirst("display_name")!.Value);
        Assert.Equal(
            new[] { Scopes.ProjectRead, Scopes.WorkRead },
            mapped.FindAll("scope").Select(c => c.Value)
        );
        Assert.Null(mapped.FindFirst("email"));
        Assert.Null(mapped.FindFirst("actor_kind"));
        Assert.Null(mapped.FindFirst("sub"));
    }

    [Theory]
    [InlineData("missing-sub")]
    [InlineData("missing-tenant")]
    [InlineData("missing-mapping")]
    [InlineData("unknown-group")]
    [InlineData("empty-tenant")]
    [InlineData("invalid-tenant")]
    [InlineData("conflicting-tenant")]
    [InlineData("conflicting-sub")]
    [InlineData("non-string-sub")]
    [InlineData("non-string-tenant")]
    [InlineData("non-string-group")]
    [InlineData("subject-whitespace")]
    [InlineData("subject-control")]
    [InlineData("subject-too-long")]
    public void MissingAmbiguousOrInvalidMappingKeepsAuthenticatedPrincipalWithoutAccess(
        string failure
    )
    {
        var claims = Claims();
        var provider = Provider();
        switch (failure)
        {
            case "missing-sub":
                claims.RemoveAll(c => c.Type == "sub");
                break;
            case "missing-tenant":
                claims.RemoveAll(c => c.Type == "hrm_tenant");
                break;
            case "missing-mapping":
                provider.ScopeMappings.Clear();
                break;
            case "unknown-group":
                claims.RemoveAll(c => c.Type == "groups");
                claims.Add(new("groups", "Allowed"));
                break;
            case "empty-tenant":
                Replace("hrm_tenant", Guid.Empty.ToString());
                break;
            case "invalid-tenant":
                Replace("hrm_tenant", "not-a-guid");
                break;
            case "conflicting-tenant":
                claims.Add(new("hrm_tenant", Guid.NewGuid().ToString()));
                break;
            case "conflicting-sub":
                claims.Add(new("sub", "another-sub"));
                break;
            case "non-string-sub":
                claims.Add(new("sub", "42", ClaimValueTypes.Integer));
                break;
            case "non-string-tenant":
                claims.Add(new("hrm_tenant", "42", ClaimValueTypes.Integer));
                break;
            case "non-string-group":
                claims.RemoveAll(c => c.Type == "groups");
                claims.Add(new("groups", "allowed", ClaimValueTypes.Boolean));
                break;
            case "subject-whitespace":
                Replace("sub", " subject");
                break;
            case "subject-control":
                Replace("sub", "subject\nname");
                break;
            case "subject-too-long":
                Replace("sub", new string('s', 200));
                break;
        }
        var mapped = Map(claims, provider);
        Assert.True(mapped.Identity!.IsAuthenticated);
        Assert.Empty(mapped.Claims);

        void Replace(string type, string value)
        {
            claims.RemoveAll(c => c.Type == type);
            claims.Add(new(type, value));
        }
    }

    [Fact]
    public void IdenticalStringDuplicatesAreNotAmbiguous()
    {
        var claims = Claims();
        claims.Add(new("sub", "Opaque:Case"));
        claims.Add(new("hrm_tenant", TenantA.ToString("D")));
        Assert.Equal("oidc:Opaque:Case", Map(claims).Identity!.Name);
    }

    [Fact]
    public void FixedTenantUsesOnlyConfiguredTenantAndDoesNotFallBackToRawClaim()
    {
        var claims = Claims();
        var fixedTenant = Guid.NewGuid();
        var provider = Provider();
        provider.Tenant = new() { Mode = "Fixed", TenantId = fixedTenant };
        Assert.Equal(
            fixedTenant.ToString("D"),
            Map(claims, provider).FindFirst("tenant_id")!.Value
        );
        provider.Tenant.TenantId = null;
        Assert.Empty(Map(claims, provider).Claims);
    }

    [Theory]
    [InlineData("scope", "other read-token admin", true)]
    [InlineData("scp", "read-token other", true)]
    [InlineData("scope", "Read-token", false)]
    [InlineData("scope", "read-token\tadmin", false)]
    [InlineData("groups", "read-token other", false)]
    [InlineData("groups", "prefix-read-token-suffix", false)]
    public void ExternalMatchingIsExactWithAsciiSpaceTokensOnlyForScopeAndScp(
        string claim,
        string value,
        bool matches
    )
    {
        var provider = Provider();
        provider.ScopeMappings =
        [
            new()
            {
                Claim = claim,
                Value = "read-token",
                Scopes = [Scopes.WorkRead],
            },
        ];
        var claims = Claims();
        claims.Add(new(claim, value));
        var mapped = Map(claims, provider);
        Assert.Equal(matches, mapped.HasClaim("scope", Scopes.WorkRead));
        Assert.False(mapped.HasClaim("scope", Scopes.Admin));
    }

    [Fact]
    public void InvalidOptionalDisplayNameDoesNotChangeIdentityOrGrant()
    {
        var claims = Claims();
        claims.Add(new("name", "Display\nInjection"));
        var mapped = Map(claims);
        Assert.Equal("oidc:Opaque:Case", mapped.Identity!.Name);
        Assert.Null(mapped.FindFirst("display_name"));
    }

    [Fact]
    public async Task ValidMappedBearerUsesMappedIdentityAndCannotBorrowApiKeyAdminScope()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "mapping-test" };
        await using var host = await OidcBearerTests.AuthHost.StartAsync(
            key,
            configuration: MappingConfiguration()
        );
        var token = Token(key, Claims());
        using var mapped = await host.SendAsync("/authenticated", token);
        Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
        var body = await mapped.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("test:Opaque:Case", body.GetProperty("subjectId").GetString());
        Assert.Equal(TenantA, body.GetProperty("tenantId").GetGuid());
        using var allowed = await host.SendAsync("/protected/work:read", token);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        using var denied = await host.SendAsync("/protected/admin", token, includeApiKey: true);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var missingTenant = Claims();
        missingTenant.RemoveAll(c => c.Type == "hrm_tenant");
        using var unmapped = await host.SendAsync(
            "/protected/work:read",
            Token(key, missingTenant),
            includeApiKey: true
        );
        Assert.Equal(HttpStatusCode.Forbidden, unmapped.StatusCode);
    }

    [Fact]
    public async Task ReloadedApiKeyCannotTakeTheReservedOidcIdentity()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "reload-test" };
        await using var host = await OidcBearerTests.AuthHost.StartAsync(
            key,
            configuration: MappingConfiguration()
        );
        using var before = await host.SendAsync("/protected/admin", null, includeApiKey: true);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        host.Configuration["Auth:ApiKeys:0:Name"] = "TEST:Opaque:Case";
        ((IConfigurationRoot)host.Configuration).Reload();
        using var after = await host.SendAsync("/protected/admin", null, includeApiKey: true);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task DisabledOidcKeepsLegacyApiKeyNamesEvenInTheProviderNamespace()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "legacy-test" };
        await using var host = await OidcBearerTests.AuthHost.StartAsync(
            key,
            enabled: false,
            configuration: new Dictionary<string, string?>
            {
                ["Auth:ApiKeys:0:Name"] = "test:legacy",
            }
        );
        using var response = await host.SendAsync("/protected/admin", null, includeApiKey: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ConfigurationChangeDoesNotEnableNamespaceGuardWithoutRegisteredOidcSchemes()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "registration-snapshot" };
        await using var host = await OidcBearerTests.AuthHost.StartAsync(
            key,
            enabled: false,
            configuration: new Dictionary<string, string?>
            {
                ["Auth:ApiKeys:0:Name"] = "test:legacy",
            }
        );
        // Sửa configuration trước lần đọc lazy IOptions đầu tiên không được tự bật auth scheme.
        host.Configuration["Auth:Oidc:Enabled"] = "true";
        using var response = await host.SendAsync("/protected/admin", null, includeApiKey: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    internal static Dictionary<string, string?> MappingConfiguration() =>
        new()
        {
            ["Auth:Oidc:Providers:0:ScopeMappings:0:Claim"] = "groups",
            ["Auth:Oidc:Providers:0:ScopeMappings:0:Value"] = "allowed",
            ["Auth:Oidc:Providers:0:ScopeMappings:0:Scopes:0"] = Scopes.WorkRead,
            ["Auth:Oidc:Providers:0:ScopeMappings:0:Scopes:1"] = Scopes.ProjectRead,
        };

    internal static string Token(SecurityKey key, IEnumerable<Claim> claims) =>
        new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(
                issuer: "https://issuer.example/realms/test",
                audience: "hrm-api",
                claims: claims,
                notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
            )
        );

    internal static List<Claim> Claims() =>
        [
            new("sub", "Opaque:Case"),
            new("hrm_tenant", TenantA.ToString("D")),
            new("groups", "allowed"),
        ];

    private ClaimsPrincipal Map(IEnumerable<Claim> claims, OidcProviderOptions? provider = null) =>
        _mapper.Map(
            new ClaimsPrincipal(new ClaimsIdentity(claims, "external")),
            provider ?? Provider(),
            "Bearer"
        );

    private static OidcProviderOptions Provider() =>
        new()
        {
            Id = "oidc",
            ScopeMappings =
            [
                new()
                {
                    Claim = "groups",
                    Value = "allowed",
                    Scopes = [Scopes.WorkRead, Scopes.ProjectRead],
                },
            ],
        };
}
