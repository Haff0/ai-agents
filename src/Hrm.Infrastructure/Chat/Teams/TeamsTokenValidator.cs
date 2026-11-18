using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Hrm.Infrastructure.Chat.Teams;

/// <summary>
/// Validates the JWT that the Bot Connector sends to the messaging endpoint, following the Bot Framework
/// authentication article: bearer scheme, RS256 signature with a key from the published key set, issuer
/// <c>https://api.botframework.com</c>, audience equal to the bot's app id, validity window (5 minute skew) and a
/// <c>serviceUrl</c> claim equal to the activity's <c>serviceUrl</c>. No way to switch validation off exists.
/// </summary>
public static class TeamsTokenValidator
{
    public const string Issuer = "https://api.botframework.com";
    public static readonly TimeSpan Skew = TimeSpan.FromMinutes(5);

    public sealed record Result(bool Valid, string Reason, string ServiceUrl = "");

    /// <param name="bearer">The raw header value, including the "Bearer " prefix.</param>
    public static async Task<Result> ValidateAsync(
        string bearer,
        string appId,
        string activityServiceUrl,
        DateTime nowUtc,
        TeamsTokenCache cache,
        Func<CancellationToken, Task<IReadOnlyDictionary<string, JsonElement>>> loadKeys,
        CancellationToken ct
    )
    {
        const string prefix = "Bearer ";
        if (!bearer.StartsWith(prefix, StringComparison.Ordinal))
            return new(false, "teams.token_missing");
        var parts = bearer[prefix.Length..].Trim().Split('.');
        if (parts.Length != 3 || appId.Length == 0)
            return new(false, "teams.token_malformed");
        try
        {
            using var header = JsonDocument.Parse(Base64Url(parts[0]));
            if (Str(header.RootElement, "alg") != "RS256")
                return new(false, "teams.token_alg");
            var kid = Str(header.RootElement, "kid");
            if (kid.Length == 0)
                return new(false, "teams.token_kid");
            var key = await cache.KeyAsync(kid, nowUtc, loadKeys, ct);
            if (key is not { } jwk)
                return new(false, "teams.token_unknown_key");
            using var rsa = RSA.Create();
            rsa.ImportParameters(
                new RSAParameters
                {
                    Modulus = Base64Url(Str(jwk, "n")),
                    Exponent = Base64Url(Str(jwk, "e")),
                }
            );
            var signed = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
            if (
                !rsa.VerifyData(
                    signed,
                    Base64Url(parts[2]),
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1
                )
            )
                return new(false, "teams.token_signature");
            using var payload = JsonDocument.Parse(Base64Url(parts[1]));
            var claims = payload.RootElement;
            if (Str(claims, "iss") != Issuer)
                return new(false, "teams.token_issuer");
            if (!Audience(claims, appId))
                return new(false, "teams.token_audience");
            var now = new DateTimeOffset(nowUtc, TimeSpan.Zero).ToUnixTimeSeconds();
            if (!Number(claims, "exp", out var exp) || exp + (long)Skew.TotalSeconds < now)
                return new(false, "teams.token_expired");
            if (Number(claims, "nbf", out var nbf) && nbf - (long)Skew.TotalSeconds > now)
                return new(false, "teams.token_not_yet_valid");
            var serviceUrl = Str(claims, "serviceurl");
            if (serviceUrl.Length == 0)
                serviceUrl = Str(claims, "serviceUrl");
            if (
                serviceUrl.Length == 0
                || !string.Equals(
                    serviceUrl.TrimEnd('/'),
                    activityServiceUrl.TrimEnd('/'),
                    StringComparison.OrdinalIgnoreCase
                )
            )
                return new(false, "teams.token_service_url");
            return new(true, "", serviceUrl);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException)
        {
            return new(false, "teams.token_malformed");
        }
    }

    private static bool Audience(JsonElement claims, string appId)
    {
        if (!claims.TryGetProperty("aud", out var aud))
            return false;
        return aud.ValueKind switch
        {
            JsonValueKind.String => aud.GetString() == appId,
            JsonValueKind.Array => aud.EnumerateArray()
                .Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == appId),
            _ => false,
        };
    }

    private static bool Number(JsonElement node, string key, out long value)
    {
        value = 0;
        return node.TryGetProperty(key, out var p)
            && p.ValueKind == JsonValueKind.Number
            && p.TryGetInt64(out value);
    }

    public static byte[] Base64Url(string text)
    {
        var value = text.Replace('-', '+').Replace('_', '/');
        value = value.PadRight(value.Length + (4 - value.Length % 4) % 4, '=');
        return Convert.FromBase64String(value);
    }

    private static string Str(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty(key, out var p)
        && p.ValueKind == JsonValueKind.String
            ? p.GetString()!
            : "";
}
