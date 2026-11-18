using System.Net;
using Hrm.Application.Abstractions.Notifications;

namespace Hrm.Tests.Notifications;

/// <summary>Resolver giả: bảng host → danh sách địa chỉ (có thể đổi giữa chừng để mô phỏng DNS rebinding).</summary>
public sealed class FakeHostResolver : IHostResolver
{
    private readonly object _gate = new();
    private readonly Dictionary<string, IReadOnlyList<IPAddress>> _hosts = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<string, Queue<IReadOnlyList<IPAddress>>> _scripted = new(
        StringComparer.OrdinalIgnoreCase
    );

    public int Calls { get; private set; }

    public FakeHostResolver Set(string host, params string[] addresses)
    {
        lock (_gate)
            _hosts[host] = addresses.Select(IPAddress.Parse).ToList();
        return this;
    }

    /// <summary>Các lần phân giải kế tiếp trả lần lượt từng danh sách; hết thì rơi về giá trị của <see cref="Set"/>.</summary>
    public FakeHostResolver Script(string host, params string[][] answers)
    {
        lock (_gate)
            _scripted[host] = new Queue<IReadOnlyList<IPAddress>>(
                answers.Select(a => (IReadOnlyList<IPAddress>)a.Select(IPAddress.Parse).ToList())
            );
        return this;
    }

    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        lock (_gate)
        {
            Calls++;
            if (_scripted.TryGetValue(host, out var queue) && queue.Count > 0)
                return Task.FromResult(queue.Dequeue());
            if (_hosts.TryGetValue(host, out var list))
                return Task.FromResult(list);
        }
        throw new System.Net.Sockets.SocketException(
            (int)System.Net.Sockets.SocketError.HostNotFound
        );
    }
}

public class IpAddressClassifierTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")] // metadata cloud
    [InlineData("169.254.0.1")]
    [InlineData("100.64.0.1")] // CGNAT
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("192.0.2.10")]
    [InlineData("198.18.0.1")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")] // link-local
    [InlineData("fc00::1")] // ULA
    [InlineData("fd12:3456::1")]
    [InlineData("ff02::1")] // multicast
    [InlineData("::ffff:127.0.0.1")] // IPv4-mapped loopback
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("64:ff9b::7f00:1")] // NAT64 tới 127.0.0.1
    [InlineData("2002:7f00:1::1")] // 6to4 tới 127.0.0.1
    [InlineData("2001:db8::1")] // tài liệu
    [InlineData("2001::1")] // Teredo
    public void Chan_dia_chi_khong_cong_khai(string text) =>
        Assert.False(IpAddressClassifier.IsPublic(IPAddress.Parse(text)), text);

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("93.184.216.34")]
    [InlineData("172.15.255.255")] // ngay dưới 172.16/12
    [InlineData("172.32.0.1")] // ngay trên 172.16/12
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2a00:1450:4001:81b::200e")]
    [InlineData("::ffff:8.8.8.8")] // IPv4-mapped công khai
    [InlineData("64:ff9b::808:808")] // NAT64 tới 8.8.8.8
    public void Cho_phep_dia_chi_cong_khai(string text) =>
        Assert.True(IpAddressClassifier.IsPublic(IPAddress.Parse(text)), text);
}

public class OutboundUrlPolicyTests
{
    private static OutboundUrlPolicy Policy(
        NotificationOptions? options = null,
        IHostResolver? resolver = null
    ) => new(options ?? new NotificationOptions(), resolver);

    [Theory]
    [InlineData("http://example.com/hook")] // không https
    [InlineData("ftp://example.com/hook")]
    [InlineData("https://127.0.0.1/hook")]
    [InlineData("https://[::1]/hook")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://10.0.0.5:8443/hook")]
    [InlineData("https://192.168.0.10/hook")]
    [InlineData("https://2130706433/hook")] // 127.0.0.1 dạng số nguyên
    [InlineData("https://0x7f.0.0.1/hook")] // 127.0.0.1 dạng hex
    [InlineData("https://localhost/hook")]
    [InlineData("https://LOCALHOST./hook")]
    [InlineData("https://service.internal/hook")]
    [InlineData("https://printer.local/hook")]
    [InlineData("https://intranet/hook")] // tên một nhãn
    [InlineData("https://user:pass@example.com/hook")] // chứa thông tin đăng nhập
    [InlineData("example.com/hook")] // không tuyệt đối
    [InlineData("")]
    public void Tu_choi_url_khong_hop_le_hoac_noi_bo(string url)
    {
        var (uri, error) = Policy().Check(url);
        Assert.Null(uri);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("https://example.com/hook")]
    [InlineData("https://hooks.slack.com/services/T000/B000/XXXX")]
    [InlineData("https://8.8.8.8/hook")]
    [InlineData("https://example.com:8443/hook?x=1")]
    public void Chap_nhan_https_toi_host_cong_khai(string url)
    {
        var (uri, error) = Policy().Check(url);
        Assert.Null(error);
        Assert.NotNull(uri);
    }

    [Fact]
    public void Url_qua_dai_bi_tu_choi()
    {
        var (uri, error) = Policy().Check("https://example.com/" + new string('a', 2100));
        Assert.Null(uri);
        Assert.Contains("at most", error);
    }

    [Fact]
    public void Allowlist_khop_chinh_xac_hoac_ten_con_nhung_khong_khop_host_la()
    {
        var policy = Policy(
            new NotificationOptions { AllowedHosts = { "hooks.slack.com", "*.example.org" } }
        );

        Assert.Null(policy.Check("https://hooks.slack.com/x").Error);
        Assert.Null(policy.Check("https://a.example.org/x").Error);
        Assert.Null(policy.Check("https://a.b.example.org/x").Error);
        Assert.NotNull(policy.Check("https://example.org/x").Error); // *.example.org không gồm apex
        Assert.NotNull(policy.Check("https://evilexample.org/x").Error); // không khớp theo hậu tố chuỗi
        Assert.NotNull(policy.Check("https://other.com/x").Error);
    }

    [Fact]
    public async Task Host_phan_giai_ve_ip_noi_bo_bi_tu_choi_luc_dang_ky()
    {
        var resolver = new FakeHostResolver()
            .Set("good.example.com", "93.184.216.34")
            .Set("bad.example.com", "10.1.2.3")
            .Set("mixed.example.com", "93.184.216.34", "127.0.0.1");
        var policy = Policy(resolver: resolver);

        Assert.Null(
            await policy.CheckResolvedAsync(
                policy.Check("https://good.example.com/x").Uri!,
                default
            )
        );
        Assert.NotNull(
            await policy.CheckResolvedAsync(policy.Check("https://bad.example.com/x").Uri!, default)
        );
        Assert.NotNull(
            await policy.CheckResolvedAsync(
                policy.Check("https://mixed.example.com/x").Uri!,
                default
            )
        );
    }

    [Fact]
    public async Task Khong_phan_giai_duoc_thi_chap_nhan_vi_dispatcher_kiem_tra_lai_luc_ket_noi()
    {
        var policy = Policy(resolver: new FakeHostResolver()); // không host nào → ném lỗi DNS
        Assert.Null(
            await policy.CheckResolvedAsync(
                policy.Check("https://unknown.example.com/x").Uri!,
                default
            )
        );
    }
}
