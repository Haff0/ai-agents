using System.Net;
using System.Net.Sockets;
using Hrm.Application.Abstractions.Notifications;

namespace Hrm.Infrastructure.Notifications;

/// <summary>Đích gọi ra bị chặn bởi chính sách chống SSRF (địa chỉ không công khai) — lỗi vĩnh viễn, không thử lại.</summary>
public sealed class OutboundBlockedException : Exception
{
    public OutboundBlockedException(string message)
        : base(message) { }
}

/// <summary>Phân giải tên miền bằng DNS hệ thống.</summary>
public sealed class SystemHostResolver : IHostResolver
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct) =>
        await Dns.GetHostAddressesAsync(host, ct);
}

/// <summary>
/// Chốt chặn SSRF ở thời điểm KẾT NỐI (plan 020): tự phân giải DNS, từ chối nếu BẤT KỲ địa chỉ nào không công khai,
/// rồi kết nối thẳng tới địa chỉ đã kiểm tra. Vì chính địa chỉ đã kiểm tra được dùng để kết nối nên DNS rebinding
/// (host trả IP công khai lúc đăng ký, IP nội bộ lúc gửi) không lách được. TLS vẫn xác thực theo tên host của request.
/// </summary>
public sealed class OutboundConnectGuard
{
    private readonly IHostResolver _resolver;

    public OutboundConnectGuard(IHostResolver resolver) => _resolver = resolver;

    /// <summary>Phân giải <paramref name="host"/> và trả các địa chỉ, hoặc ném <see cref="OutboundBlockedException"/>.</summary>
    public async Task<IReadOnlyList<IPAddress>> ResolvePublicAsync(
        string host,
        CancellationToken ct
    )
    {
        var literal = host.Trim('[', ']');
        IReadOnlyList<IPAddress> addresses = IPAddress.TryParse(literal, out var ip)
            ? new[] { ip }
            : await _resolver.ResolveAsync(host, ct);

        if (addresses.Count == 0)
            throw new OutboundBlockedException($"Host '{host}' did not resolve to any address.");

        foreach (var address in addresses)
        {
            if (!IpAddressClassifier.IsPublic(address))
                throw new OutboundBlockedException(
                    $"Host '{host}' resolves to a non-public address ({address}); request blocked."
                );
        }

        return addresses;
    }

    /// <summary><c>SocketsHttpHandler.ConnectCallback</c>.</summary>
    public async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        CancellationToken ct
    )
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await ResolvePublicAsync(endpoint.Host, ct);

        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
                last = ex;
            }
        }

        throw new HttpRequestException($"Could not connect to '{endpoint.Host}'.", last);
    }

    public static SocketsHttpHandler CreateHandler(
        OutboundConnectGuard guard,
        NotificationOptions options
    ) =>
        new()
        {
            // Không theo redirect: một 30x tới địa chỉ nội bộ là cách kinh điển để lách kiểm tra URL.
            AllowAutoRedirect = false,
            // Không đi qua proxy hệ thống: proxy sẽ nhận tên host và tự phân giải, vô hiệu chốt chặn ở trên.
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = options.RequestTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            ConnectCallback = guard.ConnectAsync,
        };
}
