using System.Globalization;
using System.Text.RegularExpressions;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Api.Contract;

public sealed class LegacyRouteHeadersMiddleware(RequestDelegate next)
{
    // Aliases remain for at least two minor releases AND through this announced date.
    public static readonly DateTimeOffset DeprecatedSince = new(
        2026,
        10,
        20,
        0,
        0,
        0,
        TimeSpan.Zero
    );
    public static readonly DateTimeOffset Sunset = new(2027, 4, 20, 0, 0, 0, TimeSpan.Zero);

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[ApiContract.VersionHeader] = ApiContract.Version;
                if (
                    !Regex.IsMatch(
                        context.Request.Path.Value ?? "",
                        "^/api/v[0-9]+(?:\\.[0-9]+)?(?:/|$)",
                        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
                    )
                )
                {
                    context.Response.Headers["Deprecation"] =
                        "@"
                        + DeprecatedSince
                            .ToUnixTimeSeconds()
                            .ToString(CultureInfo.InvariantCulture);
                    context.Response.Headers["Sunset"] = Sunset.ToString(
                        "R",
                        CultureInfo.InvariantCulture
                    );
                    context.Response.Headers.Append(
                        "Link",
                        "<https://github.com/Haff0/AI-Tool-Management/blob/main/documentation/api/api-contract.md#legacy-aliases>; rel=\"deprecation\"; type=\"text/html\""
                    );
                }
                return Task.CompletedTask;
            });
        }
        await next(context);
    }

    public static bool IsV1(HttpRequest request)
    {
        var parts = request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: >= 2 }
            && parts[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(
                parts[1],
                "^v0*1(?:\\.0+)?$",
                RegexOptions.CultureInvariant
                    | RegexOptions.IgnoreCase
                    | RegexOptions.NonBacktracking
            );
    }
}
