using System.Net;

namespace Hrm.Application.Abstractions.Notifications;

/// <summary>
/// Quy tắc cho URL đích của thông báo (plan 020, chống SSRF). Kiểm tra tại hai thời điểm:
/// (1) lúc đăng ký (<see cref="Check"/> + <see cref="CheckResolvedAsync"/>) để từ chối sớm và báo lỗi rõ ràng;
/// (2) lúc kết nối thật (OutboundConnectGuard ở Infrastructure) vì DNS có thể đổi sau khi đăng ký (DNS rebinding).
/// </summary>
public sealed class OutboundUrlPolicy
{
    private static readonly string[] InternalSuffixes =
    {
        ".localhost",
        ".local",
        ".internal",
        ".localdomain",
        ".lan",
        ".intranet",
        ".corp",
        ".home",
        ".home.arpa",
    };

    private readonly NotificationOptions _options;
    private readonly IHostResolver? _resolver;

    public OutboundUrlPolicy(NotificationOptions options, IHostResolver? resolver = null)
    {
        _options = options;
        _resolver = resolver;
    }

    /// <summary>Kiểm tra cú pháp và host (không đụng mạng). Trả URI đã chuẩn hoá hoặc lỗi.</summary>
    public (Uri? Uri, string? Error) Check(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return (null, "Url is required.");
        var text = url.Trim();
        if (text.Length > Hrm.Domain.Notifications.NotificationSubscription.MaxUrlLength)
            return (
                null,
                $"Url must be at most {Hrm.Domain.Notifications.NotificationSubscription.MaxUrlLength} characters."
            );
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return (null, "Url must be an absolute URL.");
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return (null, "Url must use https.");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return (null, "Url must not contain credentials.");
        if (string.IsNullOrEmpty(uri.Host))
            return (null, "Url must have a host.");

        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            if (
                !IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip)
                || !IpAddressClassifier.IsPublic(ip)
            )
                return (null, "Url must not target a private, loopback or link-local address.");
        }
        else
        {
            var host = NormalizeHost(uri.IdnHost);
            if (
                host == "localhost"
                || InternalSuffixes.Any(s => host.EndsWith(s, StringComparison.Ordinal))
            )
                return (null, "Url must not target an internal host name.");
            if (!host.Contains('.'))
                return (null, "Url host must be a fully qualified domain name.");
        }

        if (!IsAllowedHost(uri.IdnHost))
            return (null, "Url host is not in the allowed host list.");

        return (uri, null);
    }

    /// <summary>
    /// Phân giải DNS của host và từ chối nếu bất kỳ địa chỉ nào không công khai. Không phân giải được thì chấp nhận
    /// (không muốn từ chối vì lỗi DNS tạm thời); lúc gửi dispatcher kiểm tra lại ở thời điểm kết nối.
    /// </summary>
    public async Task<string?> CheckResolvedAsync(Uri uri, CancellationToken ct)
    {
        if (_resolver is null || uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
            return null;

        IReadOnlyList<IPAddress> addresses;
        try
        {
            addresses = await _resolver.ResolveAsync(uri.IdnHost, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }

        return addresses.Any(a => !IpAddressClassifier.IsPublic(a))
            ? "Url host resolves to a private, loopback or link-local address."
            : null;
    }

    /// <summary>Host có nằm trong allowlist không (allowlist rỗng = mọi host).</summary>
    public bool IsAllowedHost(string host)
    {
        if (_options.AllowedHosts is not { Count: > 0 } allowed)
            return true;
        var h = NormalizeHost(host);
        foreach (var entry in allowed)
        {
            if (HostMatches(h, NormalizeHost(entry ?? string.Empty)))
                return true;
        }
        return false;
    }

    /// <summary>Khớp chính xác hoặc theo mẫu <c>*.domain</c> (phải có ít nhất một nhãn con).</summary>
    private static bool HostMatches(string host, string entry)
    {
        if (entry.Length == 0)
            return false;
        if (entry.StartsWith("*.", StringComparison.Ordinal))
            return host.Length > entry.Length - 1
                && host.EndsWith(entry[1..], StringComparison.Ordinal);
        return host == entry;
    }

    private static string NormalizeHost(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();
}
