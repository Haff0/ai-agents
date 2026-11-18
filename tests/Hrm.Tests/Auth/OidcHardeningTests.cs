using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Hrm.Api.Audit;
using Hrm.Api.Auth;
using Hrm.Api.Observability;
using Hrm.Api.Tenancy;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Contracts.Api;
using Hrm.Infrastructure.Observability;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Hrm.Tests.Auth;

/// <summary>Host auth cách ly, metadata tĩnh, fake audit/logger, không startup API chính hoặc DB/provider.</summary>
public sealed class OidcHardeningTests : IDisposable
{
    private const string Issuer = "https://issuer.example/realms/test";
    private const string Audience = "hrm-api";
    private const string ApiKey = "phase3-key";
    private readonly RSA _rsa = RSA.Create(2048);
    private RsaSecurityKey SigningKey => new(_rsa) { KeyId = "phase3-test-key" };

    [Fact]
    public async Task Invalid_token_has_fixed_challenge_and_does_not_enter_response_logs_or_audit()
    {
        const string sentinel = "opaque-authorization-sentinel-never-log";
        await using var host = await HostRig.StartAsync(SigningKey);
        using var response = await host.SendAsync("Bearer " + sentinel, includeKey: true);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(
            "Bearer error=\"invalid_token\", error_description=\"The access token is invalid or expired.\"",
            Assert.Single(response.Headers.GetValues("WWW-Authenticate"))
        );
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains(ErrorCodes.AuthenticationRequired, body);
        Assert.DoesNotContain(sentinel, body + response.Headers);
        Assert.DoesNotContain(
            sentinel,
            System.Text.Json.JsonSerializer.Serialize(host.Audit.Records)
        );
        host.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler")
            .LogError(
                new InvalidOperationException(sentinel),
                "Authentication failed {Token}",
                sentinel
            );
        Assert.DoesNotContain(sentinel, string.Join("\n", host.Logs.Entries));
        Assert.Single(host.Audit.Records);
    }

    [Fact]
    public async Task Missing_bearer_token_uses_bare_challenge_and_outer_ows_is_handled_for_real_token()
    {
        await using var host = await HostRig.StartAsync(SigningKey);
        using var missing = await host.SendAsync("Bearer");
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("Bearer", Assert.Single(missing.Headers.GetValues("WWW-Authenticate")));
        using var valid = await host.SendAsync(" \tBearer " + Token() + " \t");
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
    }

    [Fact]
    public async Task Duplicate_and_oversized_headers_fail_before_metadata_even_with_a_valid_api_key()
    {
        await using var host = await HostRig.StartAsync(SigningKey, rejectMetadataReads: true);
        using var duplicate = new HttpRequestMessage(HttpMethod.Get, "/read");
        duplicate.Headers.TryAddWithoutValidation(
            "Authorization",
            new[] { "Bearer first", "Bearer second" }
        );
        duplicate.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, ApiKey);
        using var first = await host.SendAsync(duplicate);
        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        using var oversized = await host.SendAsync(
            "Bearer " + new string('x', BearerRequestClassifier.MaximumTokenLength + 1),
            includeKey: true
        );
        Assert.Equal(HttpStatusCode.Unauthorized, oversized.StatusCode);
        Assert.Equal(0, host.Metadata.Reads);
        Assert.All(host.Logs.Entries, entry => Assert.DoesNotContain("Bearer first", entry));
    }

    [Fact]
    public async Task Valid_token_denied_by_scope_is_an_authentication_success_and_a_throttled_denial()
    {
        var outcomes = new ConcurrentQueue<Dictionary<string, string>>();
        using var listener = Listen(outcomes);
        await using var host = await HostRig.StartAsync(SigningKey);
        var token = Token();
        for (var i = 0; i < 5; i++)
        {
            using var response = await host.SendAsync("Bearer " + token, "/admin");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        Assert.Equal(2, host.Audit.Records.Count);
        Assert.Contains(
            outcomes,
            labels => labels["scheme"] == "Bearer" && labels["result"] == "success"
        );
        Assert.All(
            outcomes,
            labels =>
            {
                Assert.Equal(new[] { "result", "scheme" }, labels.Keys.OrderBy(x => x).ToArray());
                Assert.Contains(labels["scheme"], new[] { "Bearer", "ApiKey" });
                Assert.Contains(labels["result"], new[] { "success", "failure", "missing" });
                Assert.DoesNotContain(token, string.Join(" ", labels.Values));
            }
        );
    }

    [Fact]
    public async Task Query_token_is_ignored_and_disabled_oidc_keeps_api_key_despite_unused_invalid_new_settings()
    {
        await using (var enabled = await HostRig.StartAsync(SigningKey))
        {
            using var query = await enabled.SendAsync(null, "/read?access_token=" + Token());
            Assert.Equal(HttpStatusCode.Unauthorized, query.StatusCode);
            Assert.Equal("ApiKey", Assert.Single(query.Headers.GetValues("WWW-Authenticate")));
        }
        await using var disabled = await HostRig.StartAsync(
            SigningKey,
            enabled: false,
            invalidUnusedSettings: true
        );
        using var legacy = await disabled.SendAsync("Bearer ignored-bad-token", includeKey: true);
        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
        Assert.Equal(0, disabled.Metadata.Reads);
    }

    [Fact]
    public void Trace_sanitizer_removes_auth_semantic_tags_and_query_without_removing_route()
    {
        const string sentinel = "never-export-auth-value";
        using var activity = new Activity("auth-test");
        activity.SetTag("http.request.header.authorization", sentinel);
        activity.SetTag("http.request.header.x-api-key", sentinel);
        activity.SetTag("http.url", sentinel);
        activity.SetTag("url.query", sentinel);
        activity.SetTag("http.route", "/api/v1/read");
        AuthenticationTelemetry.SanitizeActivity(activity);
        Assert.Equal("/api/v1/read", activity.GetTagItem("http.route"));
        Assert.DoesNotContain(activity.TagObjects, tag => Equals(tag.Value, sentinel));
    }

    [Fact]
    public void Real_serilog_factory_excludes_jwt_source_before_sink_and_real_formatter_masks_authorization_and_exception()
    {
        const string sentinel = "opaque-token-sensitive-exception-sentinel";
        var sink = new FormattingSink();
        using ILoggerFactory factory = new Serilog.Extensions.Logging.SerilogLoggerFactory(
            new LoggerConfiguration()
                .MinimumLevel.Verbose()
                .Filter.ByExcluding(ObservabilityExtensions.IsJwtBearerLog)
                .WriteTo.Sink(sink)
                .CreateLogger(),
            dispose: true
        );
        factory
            .CreateLogger("Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler")
            .LogError(new InvalidOperationException(sentinel), "JWT failed with {Token}", sentinel);
        factory
            .CreateLogger("Hrm.Api.SafeFailure")
            .LogWarning(
                new InvalidOperationException(sentinel),
                "Authentication failed {Authorization}",
                "Bearer " + sentinel
            );
        var output = Assert.Single(sink.Lines);
        Assert.DoesNotContain(sentinel, output);
        Assert.Contains("InvalidOperationException", output);
        Assert.Contains("Authentication failed", output);
    }

    private string Token() =>
        new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(
                Issuer,
                Audience,
                [new("sub", "subject"), new("groups", "readers")],
                DateTime.UtcNow.AddMinutes(-1),
                DateTime.UtcNow.AddMinutes(5),
                new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256)
            )
        );

    private static MeterListener Listen(ConcurrentQueue<Dictionary<string, string>> outcomes)
    {
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Meter.Name == "Hrm" && instrument.Name == "hrm_authentication")
                owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>(
            (_, _, tags, _) =>
            {
                var labels = new Dictionary<string, string>();
                foreach (var tag in tags)
                    labels.Add(tag.Key, tag.Value?.ToString() ?? "");
                outcomes.Enqueue(labels);
            }
        );
        listener.Start();
        return listener;
    }

    public void Dispose() => _rsa.Dispose();

    private sealed class HostRig(
        WebApplication app,
        HttpClient client,
        LogCapture logs,
        MemoryAudit audit,
        Metadata metadata
    ) : IAsyncDisposable
    {
        public IServiceProvider Services => app.Services;
        public LogCapture Logs => logs;
        public MemoryAudit Audit => audit;
        public Metadata Metadata => metadata;

        public static async Task<HostRig> StartAsync(
            SecurityKey key,
            bool enabled = true,
            bool rejectMetadataReads = false,
            bool invalidUnusedSettings = false
        )
        {
            var builder = WebApplication.CreateBuilder(
                new WebApplicationOptions { EnvironmentName = Environments.Development }
            );
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Auth:ApiKeys:0:Name"] = "phase3-key",
                    ["Auth:ApiKeys:0:KeyHash"] = Convert.ToHexString(
                        SHA256.HashData(Encoding.UTF8.GetBytes(ApiKey))
                    ),
                    ["Auth:ApiKeys:0:Scopes:0"] = Scopes.WorkRead,
                    ["Auth:ApiKeys:0:Scopes:1"] = Scopes.Admin,
                    ["Auth:Oidc:Enabled"] = enabled.ToString(),
                    ["Auth:Oidc:Providers:0:Id"] = "test",
                    ["Auth:Oidc:Providers:0:Authority"] = Issuer,
                    ["Auth:Oidc:Providers:0:Audience"] = Audience,
                    ["Auth:Oidc:Providers:0:AllowedAlgorithms:0"] = "RS256",
                    ["Auth:Oidc:Providers:0:ClockSkewSeconds"] = "0",
                    ["Auth:Oidc:Providers:0:Tenant:Mode"] = "Fixed",
                    ["Auth:Oidc:Providers:0:Tenant:TenantId"] = Guid.NewGuid().ToString(),
                    ["Auth:Oidc:Providers:0:ScopeMappings:0:Claim"] = "groups",
                    ["Auth:Oidc:Providers:0:ScopeMappings:0:Value"] = "readers",
                    ["Auth:Oidc:Providers:0:ScopeMappings:0:Scopes:0"] = Scopes.WorkRead,
                    ["RateLimit:BearerIpPermitPerMinute"] = invalidUnusedSettings ? "-1" : "300",
                    ["RateLimit:BearerMaxTrackedPartitions"] = invalidUnusedSettings
                        ? "1"
                        : "10000",
                }
            );
            builder.WebHost.UseTestServer();
            var logs = new LogCapture();
            builder.Logging.ClearProviders().AddProvider(logs);
            builder.Services.AddApiKeyAuth(builder.Configuration);
            builder.Services.AddOidcAuth(builder.Configuration);
            builder.Services.AddApiHardening(builder.Configuration);
            builder.Services.AddAuditApi();
            builder.Services.AddSingleton(new AuditDenialThrottle(2));
            var audit = new MemoryAudit();
            builder.Services.AddSingleton<IAuditLog>(audit);
            builder.Services.AddScoped<AmbientTenantContext>();
            builder.Services.AddScoped<ITenantContext>(sp =>
                sp.GetRequiredService<AmbientTenantContext>()
            );
            builder.Services.AddScoped<ITenantContextAccessor>(sp =>
                sp.GetRequiredService<AmbientTenantContext>()
            );
            var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
            configuration.SigningKeys.Add(key);
            var metadata = new Metadata(configuration, rejectMetadataReads);
            if (enabled)
                builder.Services.PostConfigure<JwtBearerOptions>(
                    JwtBearerDefaults.AuthenticationScheme,
                    jwt => jwt.ConfigurationManager = metadata
                );
            var app = builder.Build();
            app.UseRouting();
            app.UseMiddleware<RequestCorrelationMiddleware>();
            app.UseMiddleware<BearerRateLimitMiddleware>();
            app.UseRateLimiter();
            app.UseAuthentication();
            app.UseMiddleware<AuthenticationTelemetry>();
            app.UseMiddleware<TenantContextMiddleware>();
            app.UseAuditCorrelation();
            app.UseAuthorization();
            app.MapGet("/read", () => Results.Ok()).RequireAuthorization(Scopes.WorkRead);
            app.MapGet("/admin", () => Results.Ok()).RequireAuthorization(Scopes.Admin);
            await app.StartAsync();
            return new(app, app.GetTestClient(), logs, audit, metadata);
        }

        public async Task<HttpResponseMessage> SendAsync(
            string? authorization,
            string path = "/read",
            bool includeKey = false
        )
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (authorization is not null)
                request.Headers.TryAddWithoutValidation("Authorization", authorization);
            if (includeKey)
                request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, ApiKey);
            return await client.SendAsync(request);
        }

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) =>
            client.SendAsync(request);

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class Metadata(OpenIdConnectConfiguration configuration, bool rejectReads)
        : IConfigurationManager<OpenIdConnectConfiguration>
    {
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);

        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
        {
            Interlocked.Increment(ref _reads);
            if (rejectReads)
                throw new InvalidOperationException("Malformed input must not reach metadata.");
            return Task.FromResult(configuration);
        }

        public void RequestRefresh() { }
    }

    private sealed class MemoryAudit : IAuditLog
    {
        public ConcurrentQueue<AuditRecord> Records { get; } = new();

        public void Append(AuditRecord record) => Records.Enqueue(record);

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            Records.Enqueue(record);
            return Task.CompletedTask;
        }

        public Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class LogCapture : ILoggerProvider
    {
        public ConcurrentQueue<string> Entries { get; } = new();

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) =>
            new CapturingLogger(Entries);

        public void Dispose() { }

        private sealed class CapturingLogger(ConcurrentQueue<string> entries)
            : Microsoft.Extensions.Logging.ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel level,
                EventId id,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> format
            ) => entries.Enqueue(format(state, exception) + exception?.ToString());
        }
    }

    private sealed class FormattingSink : ILogEventSink
    {
        public List<string> Lines { get; } = [];

        public void Emit(LogEvent entry)
        {
            using var output = new StringWriter();
            new RedactingJsonFormatter().Format(entry, output);
            Lines.Add(output.ToString());
        }
    }
}
