using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Hrm.Api.Auth;
using Hrm.Api.Tenancy;
using Hrm.Application.Abstractions.Tenancy;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Hrm.Tests.Auth;

/// <summary>Host auth cách ly: JWT ký cục bộ, metadata tĩnh, không IdP/DB/provider.</summary>
public sealed class OidcBearerTests : IDisposable
{
    private const string Issuer = "https://issuer.example/realms/test";
    private const string Audience = "hrm-api";
    private const string ApiKey = "oidc-test-key";
    private readonly RSA _rsa = RSA.Create(2048);
    private RsaSecurityKey Key => new(_rsa) { KeyId = "test-signing-key" };

    [Fact]
    public async Task ValidJwt_AuthenticatesWithoutApplicationIdentityOrSavedToken()
    {
        await using var host = await AuthHost.StartAsync(Key);
        var jwt = host
            .Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        Assert.Equal(
            new[] { SecurityAlgorithms.RsaSha256 },
            jwt.TokenValidationParameters.ValidAlgorithms
        );
        using var response = await host.SendAsync("/authenticated", Token());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var snapshot = await response.Content.ReadFromJsonAsync<AuthSnapshot>();
        Assert.NotNull(snapshot);
        Assert.True(snapshot.Authenticated);
        Assert.Null(snapshot.Name);
        Assert.Null(snapshot.TenantId);
        Assert.Null(snapshot.SubjectId);
        Assert.Empty(snapshot.Claims);
        Assert.Empty(snapshot.Scopes);
        Assert.Null(snapshot.SavedToken);
    }

    [Theory]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-audience")]
    [InlineData("wrong-signature")]
    [InlineData("expired")]
    [InlineData("future")]
    [InlineData("unsigned")]
    [InlineData("hs256-public-key")]
    [InlineData("missing-expiry")]
    public async Task InvalidJwt_IsRejectedWithBearerChallenge(string failure)
    {
        await using var host = await AuthHost.StartAsync(Key);
        var token = Token(failure);
        using var response = await host.SendAsync("/authenticated", token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");
        Assert.DoesNotContain(token, response.Headers.ToString());
    }

    [Theory]
    [InlineData(Scopes.Admin)]
    [InlineData(Scopes.WorkRead)]
    [InlineData(Scopes.WorkWrite)]
    [InlineData(Scopes.WorkApprove)]
    [InlineData(Scopes.SearchRead)]
    [InlineData(Scopes.ProjectRead)]
    [InlineData(Scopes.ProjectWrite)]
    [InlineData(Scopes.NotificationRead)]
    [InlineData(Scopes.NotificationWrite)]
    [InlineData(Scopes.MetricsRead)]
    public async Task RawJwtScopes_DoNotAuthorizeAnyExistingPolicy_EvenWithGoodApiKey(string scope)
    {
        await using var host = await AuthHost.StartAsync(Key);
        using var response = await host.SendAsync(
            "/protected/" + scope,
            Token(),
            includeApiKey: true
        );
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("not-a-jwt")]
    [InlineData("")]
    [InlineData("wrong-issuer")]
    public async Task SelectedBearer_CannotFallBackToValidApiKey(string tokenOrFailure)
    {
        await using var host = await AuthHost.StartAsync(Key);
        var token = tokenOrFailure == "wrong-issuer" ? Token(tokenOrFailure) : tokenOrFailure;
        using var response = await host.SendAsync("/protected/admin", token, includeApiKey: true);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");
    }

    [Fact]
    public async Task ApiKeyWithoutBearer_KeepsExistingIdentityAndScope()
    {
        await using var host = await AuthHost.StartAsync(Key);
        using var response = await host.SendAsync("/authenticated", null, includeApiKey: true);
        var snapshot = await response.Content.ReadFromJsonAsync<AuthSnapshot>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(snapshot);
        Assert.Equal("key-admin", snapshot.SubjectId);
        Assert.Equal("key-admin", snapshot.Name);
        Assert.Contains(Scopes.Admin, snapshot.Scopes);
        using var protectedResponse = await host.SendAsync(
            "/protected/admin",
            null,
            includeApiKey: true
        );
        Assert.Equal(HttpStatusCode.OK, protectedResponse.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task DisabledOrMissingOidc_IgnoresBearerAndPreservesApiKey(bool? enabled)
    {
        await using var host = await AuthHost.StartAsync(Key, enabled);
        var schemes = host.Services.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.Null(await schemes.GetSchemeAsync(JwtBearerDefaults.AuthenticationScheme));
        Assert.Null(await schemes.GetSchemeAsync(OidcOptions.SelectorScheme));

        using var noKey = await host.SendAsync("/protected/admin", Token());
        Assert.Equal(HttpStatusCode.Unauthorized, noKey.StatusCode);
        Assert.Contains(noKey.Headers.WwwAuthenticate, h => h.Scheme == "ApiKey");
        using var withKey = await host.SendAsync(
            "/protected/admin",
            "not-a-jwt",
            includeApiKey: true
        );
        Assert.Equal(HttpStatusCode.OK, withKey.StatusCode);
    }

    private string Token(string? failure = null)
    {
        using var wrongRsa = failure == "wrong-signature" ? RSA.Create(2048) : null;
        SecurityKey signingKey = failure switch
        {
            "wrong-signature" => new RsaSecurityKey(wrongRsa!) { KeyId = "test-signing-key" },
            "hs256-public-key" => new SymmetricSecurityKey(_rsa.ExportSubjectPublicKeyInfo()),
            _ => Key,
        };
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(
            issuer: failure == "wrong-issuer" ? "https://other-issuer.example" : Issuer,
            audience: failure == "wrong-audience" ? "another-api" : Audience,
            claims:
            [
                new Claim("sub", "external-user"),
                new Claim("tenant_id", Guid.NewGuid().ToString()),
                new Claim("name", "key-admin"),
                new Claim(ClaimTypes.Name, "key-admin"),
                .. AuthHost.Scopes.Select(s => new Claim("scope", s)),
            ],
            notBefore: failure == "future" ? now.AddMinutes(5) : now.AddMinutes(-10),
            expires: failure switch
            {
                "expired" => now.AddMinutes(-5),
                "missing-expiry" => null,
                _ => now.AddMinutes(10),
            },
            signingCredentials: failure == "unsigned"
                ? null
                : new SigningCredentials(
                    signingKey,
                    failure == "hs256-public-key"
                        ? SecurityAlgorithms.HmacSha256
                        : SecurityAlgorithms.RsaSha256
                )
        );
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public void Dispose() => _rsa.Dispose();

    private sealed record AuthSnapshot(
        bool Authenticated,
        string? Name,
        Guid? TenantId,
        string? SubjectId,
        string[] Claims,
        string[] Scopes,
        string? SavedToken
    );

    internal sealed class AuthHost(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public static readonly string[] Scopes =
        [
            Hrm.Api.Auth.Scopes.Admin,
            Hrm.Api.Auth.Scopes.WorkRead,
            Hrm.Api.Auth.Scopes.WorkWrite,
            Hrm.Api.Auth.Scopes.WorkApprove,
            Hrm.Api.Auth.Scopes.SearchRead,
            Hrm.Api.Auth.Scopes.ProjectRead,
            Hrm.Api.Auth.Scopes.ProjectWrite,
            Hrm.Api.Auth.Scopes.NotificationRead,
            Hrm.Api.Auth.Scopes.NotificationWrite,
            Hrm.Api.Auth.Scopes.MetricsRead,
        ];

        public IServiceProvider Services => app.Services;
        public IConfiguration Configuration => app.Configuration;

        public static async Task<AuthHost> StartAsync(
            SecurityKey signingKey,
            bool? enabled = true,
            IReadOnlyDictionary<string, string?>? configuration = null,
            Action<WebApplicationBuilder>? configureServices = null,
            Action<WebApplication>? configureEndpoints = null
        )
        {
            var builder = WebApplication.CreateBuilder(
                new WebApplicationOptions { EnvironmentName = Environments.Development }
            );
            builder.Configuration.Sources.Clear();
            var config = new Dictionary<string, string?>
            {
                ["Auth:ApiKeys:0:Name"] = "key-admin",
                ["Auth:ApiKeys:0:KeyHash"] = Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(ApiKey))
                ),
            };
            for (var i = 0; i < Scopes.Length; i++)
                config[$"Auth:ApiKeys:0:Scopes:{i}"] = Scopes[i];
            if (enabled is not null)
            {
                config["Auth:Oidc:Enabled"] = enabled.Value.ToString();
                config["Auth:Oidc:Providers:0:Id"] = "test";
                config["Auth:Oidc:Providers:0:Authority"] = Issuer;
                config["Auth:Oidc:Providers:0:Audience"] = Audience;
                config["Auth:Oidc:Providers:0:AllowedAlgorithms:0"] = "RS256";
                config["Auth:Oidc:Providers:0:ClockSkewSeconds"] = "0";
            }
            foreach (var entry in configuration ?? new Dictionary<string, string?>())
                config[entry.Key] = entry.Value;
            builder.Configuration.AddInMemoryCollection(config);
            builder.WebHost.UseTestServer();
            builder.Services.AddApiKeyAuth(builder.Configuration);
            builder.Services.AddOidcAuth(builder.Configuration);
            builder.Services.AddScoped<ITenantContextAccessor, AmbientTenantContext>();
            builder.Services.AddScoped<ITenantContext>(sp =>
                sp.GetRequiredService<ITenantContextAccessor>()
            );
            if (enabled == true)
                builder.Services.PostConfigure<JwtBearerOptions>(
                    JwtBearerDefaults.AuthenticationScheme,
                    jwt =>
                    {
                        var metadata = new OpenIdConnectConfiguration { Issuer = Issuer };
                        metadata.SigningKeys.Add(signingKey);
                        jwt.ConfigurationManager =
                            new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                    }
                );
            configureServices?.Invoke(builder);

            var app = builder.Build();
            app.UseAuthentication();
            app.UseMiddleware<TenantContextMiddleware>();
            app.UseAuthorization();
            app.MapGet(
                    "/authenticated",
                    async (HttpContext http, ITenantContext tenant) =>
                        Results.Json(
                            new AuthSnapshot(
                                http.User.Identity?.IsAuthenticated == true,
                                http.User.Identity?.Name,
                                tenant.TenantId,
                                tenant.SubjectId,
                                http.User.Claims.Select(c => c.Type).ToArray(),
                                tenant.Scopes.ToArray(),
                                await http.GetTokenAsync("access_token")
                            )
                        )
                )
                .RequireAuthorization();
            foreach (var scope in Scopes)
                app.MapGet("/protected/" + scope, () => Results.Ok()).RequireAuthorization(scope);
            configureEndpoints?.Invoke(app);
            await app.StartAsync();
            return new AuthHost(app, app.GetTestClient());
        }

        public async Task<HttpResponseMessage> SendAsync(
            string path,
            string? token,
            bool includeApiKey = false
        )
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (token is not null)
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            if (includeApiKey)
                request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, ApiKey);
            return await client.SendAsync(request);
        }

        public Task<HttpResponseMessage> SendRequestAsync(HttpRequestMessage request) =>
            client.SendAsync(request);

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }
}
