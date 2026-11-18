using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Hrm.Api.Auth;

public enum BearerHeaderKind
{
    None,
    Missing,
    Present,
    Malformed,
}

/// <summary>Chỉ dùng tạm trong request, không đưa Token vào cache, log hoặc metric.</summary>
public readonly struct BearerCredential(BearerHeaderKind kind, string? token = null)
{
    public BearerHeaderKind Kind { get; } = kind;
    public string? Token { get; } = token;

    public string Fingerprint() =>
        BearerRequestClassifier.Hash(
            Kind == BearerHeaderKind.Present ? Token! : "bearer-header:" + Kind
        );

    public override string ToString() => Kind.ToString();
}

/// <summary>Nhận diện cùng selector đã đăng ký, không bật OIDC qua reload hoặc đọc query token.</summary>
public sealed class BearerRequestClassifier(IOptions<AuthenticationOptions> authentication)
{
    public const int MaximumTokenLength = 16 * 1024;
    public bool IsRegistered { get; } =
        authentication.Value.Schemes.Any(x => x.Name == OidcOptions.SelectorScheme);

    public bool IsBearerSelected(HttpContext http) => IsRegistered && HasBearerHeader(http.Request);

    public static bool HasBearerHeader(HttpRequest request)
    {
        foreach (var raw in request.Headers.Authorization)
        {
            var header = raw.AsSpan().TrimStart();
            if (
                header.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
                || (
                    header.Length > 6
                    && header[..6].Equals("Bearer", StringComparison.OrdinalIgnoreCase)
                    && header[6] is ' ' or '\t'
                )
            )
                return true;
        }
        return false;
    }

    public static BearerCredential ParseHeader(HttpRequest request)
    {
        if (!HasBearerHeader(request))
            return new(BearerHeaderKind.None);
        var values = request.Headers.Authorization;
        if (values.Count != 1)
            return new(BearerHeaderKind.Malformed);
        var header = values[0].AsSpan().Trim(" \t");
        if (header.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            return new(BearerHeaderKind.Missing);
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return new(BearerHeaderKind.Malformed);
        var token = header[7..].Trim(" \t");
        if (token.IsEmpty)
            return new(BearerHeaderKind.Missing);
        if (token.Length > MaximumTokenLength)
            return new(BearerHeaderKind.Malformed);
        foreach (var c in token)
            if (c <= ' ' || c > '~')
                return new(BearerHeaderKind.Malformed);
        return new(BearerHeaderKind.Present, token.ToString());
    }

    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
