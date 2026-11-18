using System.Net;
using System.Security.Claims;
using Hrm.Api.Audit;
using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Audit;
using Hrm.Domain.Audit;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Audit;

public sealed class BearerDeniedAuditTests
{
    [Theory]
    [InlineData(false, 401, DeniedRequestAuditor.ReasonUnauthenticated)]
    [InlineData(true, 403, DeniedRequestAuditor.ReasonInsufficientScope)]
    [InlineData(true, 403, DeniedRequestAuditor.ReasonRole)]
    public async Task Bearer_denials_share_an_ip_throttle_even_when_authenticated(
        bool authenticated,
        int status,
        string reason
    )
    {
        var audit = new MemoryAudit();
        using var provider = new ServiceCollection()
            .AddSingleton<IAuditLog>(audit)
            .BuildServiceProvider();
        var recorder = new DeniedRequestAuditor(
            new(2),
            NullLogger<DeniedRequestAuditor>.Instance,
            Classifier()
        );
        for (var i = 0; i < 5; i++)
        {
            var http = Http(provider, authenticated, bearer: true);
            http.Request.Headers.Authorization = "Bearer token-never-store-" + i;
            await recorder.RecordAsync(http, reason, status);
        }
        Assert.Equal(2, audit.Records.Count);
        Assert.All(
            audit.Records,
            entry =>
            {
                Assert.Equal(AuditActions.AuthDenied, entry.Action);
                Assert.Equal(AuditOutcome.Denied, entry.Outcome);
                Assert.Equal(
                    authenticated ? AuditActorTypes.ApiKey : AuditActorTypes.Anonymous,
                    entry.Actor!.Type
                );
                var json = System.Text.Json.JsonSerializer.Serialize(entry);
                Assert.DoesNotContain("token-never-store", json);
                Assert.DoesNotContain(IPAddress.Loopback.ToString(), json);
            }
        );
    }

    [Fact]
    public async Task Blank_mapped_principal_is_throttled_and_has_no_invented_tenant_or_subject()
    {
        var audit = new MemoryAudit();
        using var provider = new ServiceCollection()
            .AddSingleton<IAuditLog>(audit)
            .BuildServiceProvider();
        var recorder = new DeniedRequestAuditor(
            new(1),
            NullLogger<DeniedRequestAuditor>.Instance,
            Classifier()
        );
        var http = Http(provider, false, true);
        http.User = new ClaimsPrincipal(new ClaimsIdentity([], "Bearer"));
        await recorder.RecordAsync(http, DeniedRequestAuditor.ReasonInsufficientScope, 403);
        await recorder.RecordAsync(http, DeniedRequestAuditor.ReasonRole, 403);
        var entry = Assert.Single(audit.Records);
        Assert.Equal(Guid.Empty, entry.TenantId);
        Assert.Equal("unknown", entry.Actor!.Id);
    }

    [Fact]
    public async Task Authenticated_api_key_keeps_legacy_non_throttled_denials_even_with_ignored_bearer_when_oidc_off()
    {
        var audit = new MemoryAudit();
        using var provider = new ServiceCollection()
            .AddSingleton<IAuditLog>(audit)
            .BuildServiceProvider();
        var recorder = new DeniedRequestAuditor(
            new(1),
            NullLogger<DeniedRequestAuditor>.Instance,
            Classifier(false)
        );
        for (var i = 0; i < 5; i++)
            await recorder.RecordAsync(
                Http(provider, true, true),
                DeniedRequestAuditor.ReasonRole,
                403
            );
        Assert.Equal(5, audit.Records.Count);
    }

    [Fact]
    public void Full_active_throttle_never_clears_a_known_source_to_allow_churn()
    {
        var throttle = new AuditDenialThrottle(1);
        Assert.True(throttle.TryAcquire("known"));
        for (var i = 1; i < 10_000; i++)
            Assert.True(throttle.TryAcquire("source-" + i));
        Assert.False(throttle.TryAcquire("new source"));
        Assert.False(throttle.TryAcquire("known"));
        Assert.False(throttle.TryAcquire("another new source"));
    }

    [Fact]
    public async Task Audit_failure_logs_fixed_message_without_exception_contents_and_never_changes_response()
    {
        const string token = "do-not-log-this-bearer-sentinel";
        using var provider = new ServiceCollection()
            .AddSingleton<IAuditLog>(new MemoryAudit { Throw = token })
            .BuildServiceProvider();
        var logger = new CaptureLogger();
        var recorder = new DeniedRequestAuditor(new(), logger, Classifier());
        var http = Http(provider, true, true);
        http.Response.StatusCode = 403;
        await recorder.RecordAsync(http, DeniedRequestAuditor.ReasonRole, 403);
        Assert.Equal(403, http.Response.StatusCode);
        Assert.Contains("403", Assert.Single(logger.Messages));
        Assert.DoesNotContain(token, string.Join(" ", logger.Messages));
        Assert.All(logger.Exceptions, exception => Assert.Null(exception));
    }

    private static BearerRequestClassifier Classifier(bool enabled = true)
    {
        var authentication = new AuthenticationOptions();
        if (enabled)
            authentication.AddScheme(
                OidcOptions.SelectorScheme,
                x => x.HandlerType = typeof(PolicySchemeHandler)
            );
        return new(Options.Create(authentication));
    }

    private static DefaultHttpContext Http(
        IServiceProvider provider,
        bool authenticated,
        bool bearer
    )
    {
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        http.Request.Method = "GET";
        if (bearer)
            http.Request.Headers.Authorization = "Bearer sentinel";
        if (authenticated)
            http.User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new(ClaimTypes.Name, "provider:subject"),
                        new(ApiKeyAuthenticationHandler.TenantClaim, Guid.NewGuid().ToString()),
                    ],
                    bearer ? "Bearer" : "ApiKey"
                )
            );
        return http;
    }

    private sealed class MemoryAudit : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];
        public string? Throw { get; init; }

        public void Append(AuditRecord record) => Records.Add(record);

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            if (Throw is not null)
                throw new InvalidOperationException(Throw);
            Records.Add(record);
            return Task.CompletedTask;
        }

        public Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class CaptureLogger : ILogger<DeniedRequestAuditor>
    {
        public List<string> Messages { get; } = [];
        public List<Exception?> Exceptions { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            Messages.Add(formatter(state, exception));
            Exceptions.Add(exception);
        }
    }
}
