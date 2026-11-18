using System.Net;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Domain.Notifications;
using Hrm.Infrastructure.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Notifications;

/// <summary>
/// Plan 020 phase 3: chống SSRF ở thời điểm KẾT NỐI. Dùng SocketsHttpHandler thật với <see cref="OutboundConnectGuard"/>;
/// mọi địa chỉ bị chặn đều bị từ chối TRƯỚC khi mở socket nên test không cần mạng hay server nào đang lắng nghe.
/// </summary>
public class OutboundSsrfTests
{
    private static OutboundConnectGuard Guard(FakeHostResolver resolver) => new(resolver);

    private static HttpClient RealClient(
        OutboundConnectGuard guard,
        NotificationOptions? options = null
    ) =>
        new(
            OutboundConnectGuard.CreateHandler(
                guard,
                options ?? new NotificationOptions { RequestTimeoutSeconds = 3 }
            )
        )
        {
            Timeout = TimeSpan.FromSeconds(10),
        };

    private static async Task<OutboundBlockedException> BlockedAsync(HttpClient client, string url)
    {
        var ex = await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAsync(url));
        for (Exception? e = ex; e is not null; e = e.InnerException)
            if (e is OutboundBlockedException blocked)
                return blocked;
        throw new Xunit.Sdk.XunitException(
            $"Expected OutboundBlockedException in chain but got: {ex}"
        );
    }

    [Theory]
    [InlineData("https://127.0.0.1:9/hook")]
    [InlineData("https://127.0.0.1/hook")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://10.0.0.5/hook")]
    [InlineData("https://192.168.1.1:8443/hook")]
    [InlineData("https://[::1]/hook")]
    [InlineData("https://[fe80::1]/hook")]
    [InlineData("https://[::ffff:127.0.0.1]/hook")]
    public async Task Dia_chi_noi_bo_dang_literal_bi_chan_truoc_khi_mo_socket(string url)
    {
        using var client = RealClient(Guard(new FakeHostResolver()));
        var blocked = await BlockedAsync(client, url);
        Assert.Contains("non-public address", blocked.Message);
    }

    [Fact]
    public async Task Ten_mien_phan_giai_ve_ip_noi_bo_bi_chan_ke_ca_khi_chi_mot_dia_chi_trong_so_do()
    {
        var resolver = new FakeHostResolver()
            .Set("internal.example.com", "10.1.2.3")
            .Set("metadata.example.com", "169.254.169.254")
            .Set("mixed.example.com", "93.184.216.34", "127.0.0.1")
            .Set("v6.example.com", "fd00::1");
        using var client = RealClient(Guard(resolver));

        foreach (var host in new[] { "internal", "metadata", "mixed", "v6" })
        {
            var blocked = await BlockedAsync(client, $"https://{host}.example.com/hook");
            Assert.Contains("resolves to a non-public address", blocked.Message);
        }
    }

    [Fact]
    public async Task Ten_mien_khong_phan_giai_duoc_khong_duoc_coi_la_an_toan()
    {
        // Resolver giả ném lỗi DNS cho host lạ: không có địa chỉ nào để kiểm tra nên không được kết nối.
        using var client = RealClient(Guard(new FakeHostResolver()));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            client.GetAsync("https://nowhere.example.com/hook")
        );
    }

    [Fact]
    public async Task Dia_chi_cong_khai_duoc_phep_di_qua_chot_chan()
    {
        var guard = Guard(
            new FakeHostResolver().Set("ok.example.com", "93.184.216.34", "2606:2800:220:1::1")
        );

        var addresses = await guard.ResolvePublicAsync("ok.example.com", default);

        Assert.Equal(2, addresses.Count);
        Assert.Equal(
            new[] { IPAddress.Parse("8.8.8.8") },
            await guard.ResolvePublicAsync("8.8.8.8", default)
        );
        await Assert.ThrowsAsync<OutboundBlockedException>(() =>
            guard.ResolvePublicAsync("127.0.0.1", default)
        );
        await Assert.ThrowsAsync<OutboundBlockedException>(() =>
            guard.ResolvePublicAsync("[::1]", default)
        );
    }

    [Fact]
    public async Task DNS_rebinding_vuot_qua_kiem_tra_luc_dang_ky_nhung_bi_chan_luc_gui()
    {
        const string url = "https://rebind.example.com/hook";
        // Lần phân giải 1 (lúc đăng ký): IP công khai. Lần 2 (lúc gửi): kẻ tấn công đã đổi bản ghi sang IP nội bộ.
        var resolver = new FakeHostResolver().Script(
            "rebind.example.com",
            new[] { "93.184.216.34" },
            new[] { "169.254.169.254" }
        );
        var options = new NotificationOptions
        {
            SecretKey = NotificationRig.Key,
            RequestTimeoutSeconds = 3,
        };
        var policy = new OutboundUrlPolicy(options, resolver);

        // Đăng ký: cú pháp hợp lệ và DNS lúc này trả IP công khai → được chấp nhận.
        var (uri, error) = policy.Check(url);
        Assert.Null(error);
        Assert.Null(await policy.CheckResolvedAsync(uri!, default));

        // Gửi thật qua SocketsHttpHandler + chốt chặn: lần phân giải thứ hai trả IP metadata → bị chặn, dead-letter ngay.
        var guard = Guard(resolver);
        var protector = new AesGcmNotificationSecretProtector(options);
        var sender = new HttpNotificationSender(
            new SingleHandlerFactory(OutboundConnectGuard.CreateHandler(guard, options)),
            protector,
            policy,
            options
        );

        var subscription = NotificationSubscription.Create(
            Guid.NewGuid(),
            Hrm.Domain.Tenancy.DefaultIds.TenantId,
            null,
            NotificationChannelKind.Webhook,
            null,
            "rebind.example.com",
            protector.Protect(url, NotificationSecretPurposes.Url),
            protector.Protect("whsec_x", NotificationSecretPurposes.Secret),
            new[] { NotificationEventType.WorkRequestCompleted },
            "tester",
            DateTime.UtcNow
        );
        var evt = Hrm.Application.Features.Notifications.NotificationEventBuilder.Build(
            NotificationEventType.WorkRequestCompleted,
            new Hrm.Domain.Tasks.WorkRequest(Guid.NewGuid(), "t", "d"),
            "c",
            options,
            DateTime.UtcNow
        );
        var delivery = NotificationDelivery.Create(
            Guid.NewGuid(),
            subscription.TenantId,
            subscription.Id,
            evt.EventId,
            null,
            evt.Type,
            evt.ToJson(),
            DateTime.UtcNow
        );

        var result = await sender.SendAsync(delivery, subscription, default);

        Assert.Equal(SendOutcome.Permanent, result.Outcome);
        Assert.Contains("169.254.169.254", result.Error);
        Assert.Equal(2, resolver.Calls); // một lần lúc đăng ký, một lần lúc kết nối
    }

    [Fact]
    public void Handler_khong_theo_redirect_khong_dung_proxy_he_thong_va_ket_noi_qua_chot_chan()
    {
        using var handler = OutboundConnectGuard.CreateHandler(
            Guard(new FakeHostResolver()),
            new NotificationOptions()
        );

        Assert.False(handler.AllowAutoRedirect); // 30x tới địa chỉ nội bộ là cách lách kinh điển
        Assert.False(handler.UseProxy); // proxy sẽ tự phân giải tên host, vô hiệu chốt chặn
        Assert.False(handler.UseCookies);
        Assert.NotNull(handler.ConnectCallback);
    }

    [Fact]
    public async Task HttpClient_dang_ky_trong_DI_cung_di_qua_chot_chan()
    {
        // Cùng cấu hình DI của API/Worker: client tên "hrm-notifications" không được gọi vào loopback.
        await using var factory = new NotificationApiFactory();
        var clients = factory.Services.GetRequiredService<IHttpClientFactory>();
        using var client = clients.CreateClient(HttpNotificationSender.HttpClientName);

        var ex = await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            client.GetAsync("https://127.0.0.1:9/")
        );
        var blocked = false;
        for (Exception? e = ex; e is not null; e = e.InnerException)
            blocked |= e is OutboundBlockedException;
        Assert.True(blocked, ex.ToString());
    }

    [Fact]
    public async Task Localhost_that_qua_DNS_he_thong_bi_chan()
    {
        using var client = RealClient(new OutboundConnectGuard(new SystemHostResolver()));
        await BlockedAsync(client, "https://localhost:9/");
    }

    private sealed class SingleHandlerFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public SingleHandlerFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) =>
            new(_handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
