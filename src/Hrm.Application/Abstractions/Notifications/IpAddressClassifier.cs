using System.Net;
using System.Net.Sockets;

namespace Hrm.Application.Abstractions.Notifications;

/// <summary>
/// Phân loại địa chỉ IP cho kiểm tra SSRF (plan 020): chỉ địa chỉ unicast toàn cầu (công khai) mới được gọi ra.
/// Chặn loopback, private (RFC 1918), CGNAT, link-local (gồm metadata cloud 169.254.169.254), ULA, multicast,
/// dải tài liệu/benchmark và các dạng IPv6 nhúng IPv4 (mapped, NAT64, 6to4) khi IPv4 bên trong không công khai.
/// Cách tiếp cận allowlist cho IPv6: ngoài <c>2000::/3</c> đều bị chặn.
/// </summary>
public static class IpAddressClassifier
{
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        var b = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPublicV4(b),
            AddressFamily.InterNetworkV6 => IsPublicV6(b),
            _ => false,
        };
    }

    private static bool IsPublicV4(ReadOnlySpan<byte> b)
    {
        if (b[0] == 0)
            return false; // 0.0.0.0/8 "this network"
        if (b[0] == 10)
            return false; // 10/8
        if (b[0] == 100 && (b[1] & 0xC0) == 64)
            return false; // 100.64/10 CGNAT
        if (b[0] == 127)
            return false; // 127/8 loopback
        if (b[0] == 169 && b[1] == 254)
            return false; // 169.254/16 link-local (metadata)
        if (b[0] == 172 && (b[1] & 0xF0) == 16)
            return false; // 172.16/12
        if (b[0] == 192 && b[1] == 0 && b[2] == 0)
            return false; // 192.0.0/24 IETF
        if (b[0] == 192 && b[1] == 0 && b[2] == 2)
            return false; // 192.0.2/24 TEST-NET-1
        if (b[0] == 192 && b[1] == 88 && b[2] == 99)
            return false; // 192.88.99/24 6to4 relay
        if (b[0] == 192 && b[1] == 168)
            return false; // 192.168/16
        if (b[0] == 198 && (b[1] & 0xFE) == 18)
            return false; // 198.18/15 benchmark
        if (b[0] == 198 && b[1] == 51 && b[2] == 100)
            return false; // 198.51.100/24 TEST-NET-2
        if (b[0] == 203 && b[1] == 0 && b[2] == 113)
            return false; // 203.0.113/24 TEST-NET-3
        if (b[0] >= 224)
            return false; // 224/4 multicast, 240/4 reserved, broadcast
        return true;
    }

    private static bool IsPublicV6(ReadOnlySpan<byte> b)
    {
        // 64:ff9b::/96 NAT64: kiểm tra IPv4 nhúng ở 4 byte cuối.
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && IsZero(b.Slice(4, 8)))
            return IsPublicV4(b.Slice(12, 4));

        // Chỉ chấp nhận global unicast 2000::/3.
        if ((b[0] & 0xE0) != 0x20)
            return false;

        if (b[0] == 0x20 && b[1] == 0x02)
            return IsPublicV4(b.Slice(2, 4)); // 2002::/16 6to4
        if (b[0] == 0x20 && b[1] == 0x01)
        {
            if (b[2] == 0x00 && b[3] == 0x00)
                return false; // 2001::/32 Teredo
            if (b[2] == 0x0D && b[3] == 0xB8)
                return false; // 2001:db8::/32 tài liệu
            if (b[2] == 0x00 && b[3] == 0x02 && b[4] == 0x00 && b[5] == 0x00)
                return false; // 2001:2::/48 benchmark
            if (b[2] == 0x00 && (b[3] & 0xF0) == 0x10)
                return false; // 2001:10::/28 ORCHID
        }
        return true;
    }

    private static bool IsZero(ReadOnlySpan<byte> bytes)
    {
        foreach (var x in bytes)
            if (x != 0)
                return false;
        return true;
    }
}
