using System.Text.Json;
using Hrm.Application.Abstractions.Providers;
using Hrm.Infrastructure.Providers;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Providers;

public sealed class ProviderClassifierTests
{
    public static IEnumerable<object?[]> Fixtures()
    {
        using var doc = JsonDocument.Parse(
            File.ReadAllText(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "Providers",
                    "Fixtures",
                    "provider-errors.json"
                )
            )
        );
        Assert.True(doc.RootElement.GetProperty("IsSynthetic").GetBoolean());
        foreach (var item in doc.RootElement.GetProperty("Cases").EnumerateArray())
            yield return
            [
                item.GetProperty("Cli").GetString(),
                item.GetProperty("ExitCode").GetInt32(),
                item.GetProperty("Stderr").GetString(),
                item.GetProperty("Stdout").GetString(),
                item.GetProperty("Kind").GetString(),
                item.GetProperty("RetrySeconds").ValueKind == JsonValueKind.Null
                    ? null
                    : item.GetProperty("RetrySeconds").GetInt32(),
            ];
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void RepresentativeOutputIsClassifiedWithoutTreatingSuccessfulTaskTextAsProviderError(
        string cli,
        int exit,
        string stderr,
        string stdout,
        string? expected,
        int? retrySeconds
    )
    {
        using var defaults = ProviderTestSupport.Defaults();
        var now = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var result = defaults
            .GetRequiredService<IProviderErrorClassifier>()
            .Classify(cli, ProviderTestSupport.Result(exit, stderr, stdout), now);
        Assert.Equal(expected, result?.Kind.ToString());
        Assert.Equal(
            retrySeconds is { } seconds ? now.AddSeconds(seconds) : (DateTime?)null,
            result?.RetryAfterUtc
        );
    }

    [Fact]
    public void TimeoutIsNotATransientProviderErrorAndAnsiCannotHideError()
    {
        using var defaults = ProviderTestSupport.Defaults();
        var classifier = defaults.GetRequiredService<IProviderErrorClassifier>();
        Assert.Null(
            classifier.Classify(
                "claude",
                ProviderTestSupport.Result(-1, "429", timeout: true),
                DateTime.UtcNow
            )
        );
        Assert.Equal(
            ProviderFailureKind.RateLimited,
            classifier
                .Classify(
                    "claude",
                    ProviderTestSupport.Result(1, "\u001b[31m429\u001b[0m"),
                    DateTime.UtcNow
                )!
                .Kind
        );
    }

    [Fact]
    public void HttpDateAndLongRetryAfterAreNotShortenedToTheLocalBackoff()
    {
        using var defaults = ProviderTestSupport.Defaults();
        var classifier = defaults.GetRequiredService<IProviderErrorClassifier>();
        var now = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(
            now.AddHours(1),
            classifier
                .Classify(
                    "claude",
                    ProviderTestSupport.Result(1, "429 Retry-After: Tue, 01 Jan 2030 01:00:00 GMT"),
                    now
                )!
                .RetryAfterUtc
        );
        Assert.True(
            classifier
                .Classify(
                    "claude",
                    ProviderTestSupport.Result(1, "429 retry-after: 9999999999"),
                    now
                )!
                .RetryAfterUtc > now.AddMinutes(30)
        );
    }

    [Fact]
    public void MalformedOrUnboundedRegexFailsAtStartup()
    {
        foreach (var pattern in new[] { "(", "(?<=x)y", "" })
        {
            var policy = ProviderTestSupport.Policy();
            policy.ErrorPatterns.Add(
                new() { Kind = ProviderFailureKind.RateLimited, Pattern = pattern }
            );
            Assert.Throws<InvalidOperationException>(() => ProviderTestSupport.Registry(policy));
        }
    }

    [Theory]
    [InlineData(0, 2, 1800)]
    [InlineData(2, 11, 1800)]
    [InlineData(2, 2, 1801)]
    public void PolicyCannotDisableConcurrencyOrExceedRetryWindow(
        int concurrency,
        int retries,
        int wait
    )
    {
        var policy = ProviderTestSupport.Policy();
        policy.MaxConcurrency = concurrency;
        policy.MaxRetries = retries;
        policy.MaxWaitSeconds = wait;
        Assert.Throws<InvalidOperationException>(() => ProviderTestSupport.Registry(policy));
    }
}
