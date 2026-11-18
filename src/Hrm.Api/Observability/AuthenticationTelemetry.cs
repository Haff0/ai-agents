using System.Diagnostics;
using System.Diagnostics.Metrics;
using Hrm.Api.Auth;
using Hrm.Application.Observability;

namespace Hrm.Api.Observability;

/// <summary>Chỉ nhãn scheme/result đóng, không subject/token/IP hoặc fingerprint.</summary>
public sealed class AuthenticationTelemetry(
    RequestDelegate next,
    BearerRequestClassifier classifier
)
{
    private static readonly Counter<long> Authentication = HrmTelemetry.Meter.CreateCounter<long>(
        "hrm_authentication",
        "{attempt}",
        "Authentication outcomes after the pre-authentication rate limit."
    );

    public Task InvokeAsync(HttpContext http)
    {
        var bearer = classifier.IsBearerSelected(http);
        var provided = bearer
            ? BearerRequestClassifier.ParseHeader(http.Request).Kind
                is BearerHeaderKind.Present
                    or BearerHeaderKind.Malformed
            : !string.IsNullOrWhiteSpace(
                http.Request.Headers[ApiKeyAuthenticationHandler.HeaderName]
            );
        Record(bearer, http.User.Identity?.IsAuthenticated == true, provided);
        return next(http);
    }

    public static void Record(bool bearer, bool authenticated, bool credentialProvided) =>
        Authentication.Add(
            1,
            new KeyValuePair<string, object?>("scheme", bearer ? "Bearer" : "ApiKey"),
            new KeyValuePair<string, object?>(
                "result",
                authenticated ? "success"
                    : credentialProvided ? "failure"
                    : "missing"
            )
        );

    public static void SanitizeActivity(Activity activity)
    {
        foreach (var tag in activity.TagObjects.ToArray())
        {
            var name = tag.Key.Replace("_", "").Replace("-", "").Replace(".", "");
            if (
                name.Contains("authorization", StringComparison.OrdinalIgnoreCase)
                || name.Contains("xapikey", StringComparison.OrdinalIgnoreCase)
                || tag.Key is "url.query" or "http.url"
            )
                activity.SetTag(tag.Key, null);
        }
    }
}
