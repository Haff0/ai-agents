using System.Net;
using Hrm.Api.Auth;
using Hrm.Contracts.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Hrm.Tests.Auth;

public sealed class BearerRateLimitTests
{
    [Theory]
    [InlineData(null, BearerHeaderKind.None)]
    [InlineData("Basic other", BearerHeaderKind.None)]
    [InlineData("Bearer", BearerHeaderKind.Missing)]
    [InlineData("Bearer   ", BearerHeaderKind.Missing)]
    [InlineData(" \tBearer abc.def \t", BearerHeaderKind.Present)]
    [InlineData("Bearer abc def", BearerHeaderKind.Malformed)]
    [InlineData("Bearer abc\tdef", BearerHeaderKind.Malformed)]
    [InlineData("Bearer\tabc", BearerHeaderKind.Malformed)]
    [InlineData("Bearer abc\u007f", BearerHeaderKind.Malformed)]
    [InlineData("Bearer abc\u00e9", BearerHeaderKind.Malformed)]
    [InlineData("\u00a0Bearer abc", BearerHeaderKind.Malformed)]
    public void Header_shape_is_bounded_and_never_promotes_malformed_bearer_to_legacy(
        string? header,
        BearerHeaderKind expected
    )
    {
        var http = Http(header);
        var value = BearerRequestClassifier.ParseHeader(http.Request);
        Assert.Equal(expected, value.Kind);
        Assert.Equal(64, value.Fingerprint().Length);
        if (expected == BearerHeaderKind.Malformed)
        {
            Assert.Null(value.Token);
            Assert.True(Classifier().IsBearerSelected(http));
        }
        Assert.DoesNotContain("abc", value.ToString());
    }

    [Fact]
    public void Duplicate_and_oversized_headers_share_fixed_malformed_fingerprint_without_raw_token()
    {
        var duplicate = Http();
        duplicate.Request.Headers.Authorization = new StringValues([
            "Bearer first",
            "Bearer second",
        ]);
        var huge = Http(
            "Bearer " + new string('x', BearerRequestClassifier.MaximumTokenLength + 1)
        );
        var a = BearerRequestClassifier.ParseHeader(duplicate.Request);
        var b = BearerRequestClassifier.ParseHeader(huge.Request);
        Assert.Equal(BearerHeaderKind.Malformed, a.Kind);
        Assert.Equal(BearerHeaderKind.Malformed, b.Kind);
        Assert.Null(a.Token);
        Assert.Null(b.Token);
        Assert.Equal(a.Fingerprint(), b.Fingerprint());
        Assert.True(Classifier().IsBearerSelected(duplicate));
        Assert.Equal(
            BearerHeaderKind.Present,
            BearerRequestClassifier
                .ParseHeader(
                    Http(
                        "Bearer " + new string('x', BearerRequestClassifier.MaximumTokenLength)
                    ).Request
                )
                .Kind
        );
    }

    [Fact]
    public void Many_credentials_behind_one_proxy_keep_individual_pair_quotas()
    {
        var state = new BearerRateLimitState(new());
        var ip = Hash("shared proxy");
        for (var i = 0; i < 120; i++)
            Assert.True(state.TryAcquire(ip, Hash("token-" + i)).IsAcquired);
        Assert.Equal(121, state.TrackedPartitions);
        for (var i = 0; i < 29; i++)
            Assert.True(state.TryAcquire(ip, Hash("token-0")).IsAcquired);
        Assert.False(state.TryAcquire(ip, Hash("token-0")).IsAcquired);
        Assert.True(state.TryAcquire(ip, Hash("token-1")).IsAcquired);
    }

    [Fact]
    public void Rotating_tokens_still_spends_the_shared_ip_budget()
    {
        var state = new BearerRateLimitState(
            new() { PermitPerMinute = 1, BearerIpPermitPerMinute = 3 }
        );
        var ip = Hash("a");
        for (var i = 0; i < 3; i++)
            Assert.True(state.TryAcquire(ip, Hash("new-token-" + i)).IsAcquired);
        var denied = state.TryAcquire(ip, Hash("another-new-token"));
        Assert.False(denied.IsAcquired);
        Assert.InRange(denied.RetryAfterSeconds, 1, 60);
        Assert.True(state.TryAcquire(Hash("different ip"), Hash("another-new-token")).IsAcquired);
    }

    [Fact]
    public void Capacity_denies_new_partitions_without_eviction_or_reset_of_active_windows()
    {
        var time = new Clock();
        var state = new BearerRateLimitState(
            new()
            {
                PermitPerMinute = 2,
                BearerIpPermitPerMinute = 10,
                BearerMaxTrackedPartitions = 3,
            },
            time
        );
        var ip = Hash("a");
        Assert.True(state.TryAcquire(ip, Hash("one")).IsAcquired);
        Assert.True(state.TryAcquire(ip, Hash("two")).IsAcquired);
        Assert.False(state.TryAcquire(ip, Hash("three")).IsAcquired);
        Assert.False(state.TryAcquire(Hash("new ip"), Hash("four")).IsAcquired);
        Assert.Equal(3, state.TrackedPartitions);
        Assert.True(state.TryAcquire(ip, Hash("one")).IsAcquired);
        Assert.False(state.TryAcquire(ip, Hash("one")).IsAcquired);
        Assert.Equal(3, state.TrackedPartitions);
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(state.TryAcquire(ip, Hash("three")).IsAcquired);
        Assert.Equal(2, state.TrackedPartitions);
    }

    [Fact]
    public void Concurrent_requests_cannot_spend_more_than_one_pair_window()
    {
        var state = new BearerRateLimitState(new());
        var acquired = 0;
        Parallel.For(
            0,
            500,
            _ =>
            {
                if (state.TryAcquire(Hash("ip"), Hash("same token")).IsAcquired)
                    Interlocked.Increment(ref acquired);
            }
        );
        Assert.Equal(30, acquired);
        Assert.Equal(2, state.TrackedPartitions);
    }

    [Fact]
    public async Task Bearer_with_rotating_api_keys_is_still_limited_before_authentication()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var authenticated = 0;
        var state = new BearerRateLimitState(
            new() { PermitPerMinute = 1, BearerIpPermitPerMinute = 10 }
        );
        var middleware = new BearerRateLimitMiddleware(
            _ =>
            {
                authenticated++;
                return Task.CompletedTask;
            },
            Classifier(),
            state
        );
        var first = Http("Bearer marker", provider);
        first.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = "key-one";
        await middleware.InvokeAsync(first);
        var second = Http("Bearer marker", provider);
        second.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = "key-two";
        await middleware.InvokeAsync(second);
        Assert.Equal(1, authenticated);
        Assert.Equal(429, second.Response.StatusCode);
        Assert.NotEmpty(second.Response.Headers.RetryAfter.ToString());
        second.Response.Body.Position = 0;
        var response = await new StreamReader(second.Response.Body).ReadToEndAsync();
        Assert.Contains(ErrorCodes.RateLimited, response);
        Assert.DoesNotContain("marker", response);
        Assert.DoesNotContain(Hash("marker"), response);
    }

    [Fact]
    public async Task Disabled_oidc_and_health_do_not_consume_bearer_partitions()
    {
        var state = new BearerRateLimitState(new());
        var next = 0;
        var disabled = new BearerRateLimitMiddleware(
            _ =>
            {
                next++;
                return Task.CompletedTask;
            },
            Classifier(false),
            state
        );
        for (var i = 0; i < 120; i++)
            await disabled.InvokeAsync(Http("Bearer junk"));
        var enabled = new BearerRateLimitMiddleware(
            _ =>
            {
                next++;
                return Task.CompletedTask;
            },
            Classifier(),
            state
        );
        var health = Http("Bearer junk");
        health.Request.Path = "/health/live";
        await enabled.InvokeAsync(health);
        Assert.Equal(121, next);
        Assert.Equal(0, state.TrackedPartitions);
    }

    [Fact]
    public void New_settings_are_validated_only_for_a_registered_oidc_selector()
    {
        var invalid = new RateLimitSettings
        {
            PermitPerMinute = 0,
            BearerIpPermitPerMinute = -1,
            BearerMaxTrackedPartitions = 1,
        };
        Assert.True(
            new RateLimitSettingsValidator(Classifier(false)).Validate(null, invalid).Succeeded
        );
        Assert.True(new RateLimitSettingsValidator(Classifier()).Validate(null, invalid).Failed);
        Assert.True(new RateLimitSettingsValidator(Classifier()).Validate(null, new()).Succeeded);
        Assert.Throws<ArgumentException>(() => new BearerRateLimitState(invalid));
    }

    private static string Hash(string value) => BearerRequestClassifier.Hash(value);

    private static BearerRequestClassifier Classifier(bool registered = true)
    {
        var options = new AuthenticationOptions();
        if (registered)
            options.AddScheme(
                OidcOptions.SelectorScheme,
                x => x.HandlerType = typeof(PolicySchemeHandler)
            );
        return new(Options.Create(options));
    }

    private static DefaultHttpContext Http(
        string? authorization = null,
        IServiceProvider? provider = null
    )
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        http.Request.Path = "/api/v1/test";
        if (authorization is not null)
            http.Request.Headers.Authorization = authorization;
        if (provider is not null)
            http.RequestServices = provider;
        http.Response.Body = new MemoryStream();
        return http;
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 10, 30, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
