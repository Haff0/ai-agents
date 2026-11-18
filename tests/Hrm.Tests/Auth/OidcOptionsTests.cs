using Hrm.Api.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Auth;

public sealed class OidcOptionsTests
{
    [Theory]
    [InlineData("authority-http")]
    [InlineData("authority-relative")]
    [InlineData("authority-query")]
    [InlineData("authority-userinfo")]
    [InlineData("no-provider")]
    [InlineData("two-providers")]
    [InlineData("duplicate-id")]
    [InlineData("bad-id")]
    [InlineData("missing-audience")]
    [InlineData("negative-skew")]
    [InlineData("excessive-skew")]
    [InlineData("no-algorithms")]
    [InlineData("none")]
    [InlineData("hs256")]
    [InlineData("unknown-algorithm")]
    [InlineData("tenant-mode")]
    [InlineData("tenant-claim")]
    [InlineData("fixed-missing-tenant")]
    [InlineData("fixed-empty-tenant")]
    [InlineData("unknown-scope")]
    [InlineData("empty-mapping-value")]
    [InlineData("empty-mapping-scopes")]
    [InlineData("space-delimited-mapping-value")]
    public void Enabled_InvalidConfiguration_FailsClosed(string failure)
    {
        var options = ValidOptions();
        var provider = options.Providers[0];
        switch (failure)
        {
            case "authority-http":
                provider.Authority = "http://issuer.example";
                break;
            case "authority-relative":
                provider.Authority = "/issuer";
                break;
            case "authority-query":
                provider.Authority += "?token=value";
                break;
            case "authority-userinfo":
                provider.Authority = "https://user:password@issuer.example";
                break;
            case "no-provider":
                options.Providers.Clear();
                break;
            case "two-providers":
                options.Providers.Add(new() { Id = "other" });
                break;
            case "duplicate-id":
                options.Providers.Add(new() { Id = "TEST" });
                break;
            case "bad-id":
                provider.Id = "issuer:collision";
                break;
            case "missing-audience":
                provider.Audience = " ";
                break;
            case "negative-skew":
                provider.ClockSkewSeconds = -1;
                break;
            case "excessive-skew":
                provider.ClockSkewSeconds = 121;
                break;
            case "no-algorithms":
                provider.AllowedAlgorithms = [];
                break;
            case "none":
                provider.AllowedAlgorithms = ["none"];
                break;
            case "hs256":
                provider.AllowedAlgorithms = ["HS256"];
                break;
            case "unknown-algorithm":
                provider.AllowedAlgorithms = ["unrecognised"];
                break;
            case "tenant-mode":
                provider.Tenant.Mode = "Unsupported";
                break;
            case "tenant-claim":
                provider.Tenant.Claim = " ";
                break;
            case "fixed-missing-tenant":
                provider.Tenant = new() { Mode = "Fixed" };
                break;
            case "fixed-empty-tenant":
                provider.Tenant = new() { Mode = "Fixed", TenantId = Guid.Empty };
                break;
            case "unknown-scope":
                provider.ScopeMappings =
                [
                    new()
                    {
                        Claim = "groups",
                        Value = "group",
                        Scopes = ["unsupported:scope"],
                    },
                ];
                break;
            case "empty-mapping-value":
                provider.ScopeMappings = [new() { Claim = "groups", Scopes = [Scopes.WorkRead] }];
                break;
            case "empty-mapping-scopes":
                provider.ScopeMappings = [new() { Claim = "groups", Value = "group" }];
                break;
            case "space-delimited-mapping-value":
                provider.ScopeMappings =
                [
                    new()
                    {
                        Claim = "scope",
                        Value = "read write",
                        Scopes = [Scopes.WorkRead],
                    },
                ];
                break;
        }
        var result = Validator(Environments.Production).Validate(null, options);
        Assert.True(result.Failed);
        Assert.DoesNotContain("password", string.Join(";", result.Failures ?? []));
    }

    [Theory]
    [InlineData("Development", "http://localhost:8080/realms/test", true)]
    [InlineData("Development", "http://127.0.0.1:8080/realms/test", true)]
    [InlineData("Development", "http://[::1]:8080/realms/test", true)]
    [InlineData("Development", "http://issuer.example/realms/test", false)]
    [InlineData("Production", "http://localhost:8080/realms/test", false)]
    [InlineData("Staging", "http://localhost:8080/realms/test", false)]
    [InlineData("Production", "https://issuer.example/realms/test", true)]
    public void Authority_OnlyPermitsLocalHttpInDevelopment(
        string environment,
        string authority,
        bool valid
    )
    {
        var options = ValidOptions();
        options.Providers[0].Authority = authority;
        Assert.Equal(valid, Validator(environment).Validate(null, options).Succeeded);
    }

    [Fact]
    public void Disabled_InvalidUnusedProvider_DoesNotBreakExistingApiKeyConfiguration()
    {
        var options = new OidcOptions { Enabled = false, Providers = [new()] };
        Assert.True(Validator(Environments.Production).Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData(true, "test:external-subject", false)]
    [InlineData(true, "TEST:external-subject", false)]
    [InlineData(false, "test:legacy", true)]
    [InlineData(true, "test-client", true)]
    public void ReservedProviderNamespaceFailsStartupWithoutExposingTheKeyName(
        bool enabled,
        string name,
        bool valid
    )
    {
        var options = ValidOptions();
        options.Enabled = enabled;
        var result = Validator(Environments.Production, name).Validate(null, options);
        Assert.Equal(valid, result.Succeeded);
        Assert.DoesNotContain(name, string.Join(";", result.Failures ?? []));
    }

    [Fact]
    public async Task InvalidEnabledConfiguration_FailsDuringHostStartup()
    {
        using var host = new HostBuilder()
            .UseEnvironment(Environments.Production)
            .ConfigureAppConfiguration(
                (_, config) =>
                    config.AddInMemoryCollection(
                        new Dictionary<string, string?> { ["Auth:Oidc:Enabled"] = "true" }
                    )
            )
            .ConfigureServices(
                (context, services) =>
                {
                    services.AddApiKeyAuth(context.Configuration);
                    services.AddOidcAuth(context.Configuration);
                }
            )
            .Build();
        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    private static OidcOptions ValidOptions() =>
        new()
        {
            Enabled = true,
            Providers =
            [
                new()
                {
                    Id = "test",
                    Authority = "https://issuer.example",
                    Audience = "hrm-api",
                    AllowedAlgorithms = ["RS256", "ES256"],
                },
            ],
        };

    private static OidcOptionsValidator Validator(string environment, params string[] keyNames) =>
        new(
            new TestEnvironment { EnvironmentName = environment },
            Options.Create(
                new ApiKeyOptions
                {
                    ApiKeys = keyNames.Select(name => new ApiKeyEntry { Name = name }).ToList(),
                }
            )
        );

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = nameof(OidcOptionsTests);
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
