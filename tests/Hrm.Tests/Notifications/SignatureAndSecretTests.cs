using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Contracts.Notifications;
using Hrm.Infrastructure.Notifications;

namespace Hrm.Tests.Notifications;

public class WebhookSignatureTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("{\"eventId\":\"1\"}");

    [Fact]
    public void Chu_ky_co_dang_sha256_hex_va_kiem_chung_duoc_bang_secret()
    {
        var ts = Now.ToUnixTimeSeconds();
        var sig = WebhookSignature.Compute("whsec_abc", ts, Body);

        Assert.StartsWith("sha256=", sig);
        Assert.Equal(7 + 64, sig.Length);
        Assert.True(WebhookSignature.Verify("whsec_abc", ts.ToString(), sig, Body, Now));
    }

    [Fact]
    public void Chu_ky_khop_voi_HMAC_SHA256_cua_timestamp_cham_body()
    {
        // Bên nhận tự tính độc lập với thư viện: HMAC-SHA256(secret, "<ts>." + body).
        var ts = Now.ToUnixTimeSeconds();
        var mac = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("s3cret"),
            Encoding.UTF8.GetBytes($"{ts}.{{\"eventId\":\"1\"}}")
        );
        Assert.Equal(
            "sha256=" + Convert.ToHexString(mac).ToLowerInvariant(),
            WebhookSignature.Compute("s3cret", ts, Body)
        );
    }

    [Fact]
    public void Sai_secret_hoac_sua_body_hoac_sua_timestamp_deu_bi_tu_choi()
    {
        var ts = Now.ToUnixTimeSeconds();
        var sig = WebhookSignature.Compute("secret", ts, Body);

        Assert.False(WebhookSignature.Verify("other", ts.ToString(), sig, Body, Now));
        Assert.False(
            WebhookSignature.Verify(
                "secret",
                ts.ToString(),
                sig,
                Encoding.UTF8.GetBytes("{\"eventId\":\"2\"}"),
                Now
            )
        );
        // Đổi timestamp trong header cho "tươi" lại để replay: chữ ký không còn khớp vì timestamp nằm trong phần được ký.
        Assert.False(WebhookSignature.Verify("secret", (ts + 1).ToString(), sig, Body, Now));
    }

    [Fact]
    public void Chong_replay_timestamp_qua_cu_hoac_o_tuong_lai_xa_bi_tu_choi()
    {
        var old = Now.AddMinutes(-6).ToUnixTimeSeconds();
        var future = Now.AddMinutes(6).ToUnixTimeSeconds();
        var fresh = Now.AddMinutes(-4).ToUnixTimeSeconds();

        Assert.False(
            WebhookSignature.Verify(
                "s",
                old.ToString(),
                WebhookSignature.Compute("s", old, Body),
                Body,
                Now
            )
        );
        Assert.False(
            WebhookSignature.Verify(
                "s",
                future.ToString(),
                WebhookSignature.Compute("s", future, Body),
                Body,
                Now
            )
        );
        Assert.True(
            WebhookSignature.Verify(
                "s",
                fresh.ToString(),
                WebhookSignature.Compute("s", fresh, Body),
                Body,
                Now
            )
        );
        // Dung sai tuỳ chỉnh.
        Assert.True(
            WebhookSignature.Verify(
                "s",
                old.ToString(),
                WebhookSignature.Compute("s", old, Body),
                Body,
                Now,
                TimeSpan.FromMinutes(10)
            )
        );
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "sha256=ab")]
    [InlineData("abc", "sha256=ab")]
    [InlineData("1760097600", "")]
    [InlineData("1760097600", "md5=deadbeef")]
    [InlineData("-5", "sha256=ab")]
    public void Header_thieu_hoac_sai_dinh_dang_bi_tu_choi_khong_nem_loi(string? ts, string? sig) =>
        Assert.False(WebhookSignature.Verify("s", ts, sig, Body, Now));
}

public class NotificationSecretProtectorTests
{
    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static AesGcmNotificationSecretProtector Protector(string? key) =>
        new(new NotificationOptions { SecretKey = key });

    [Fact]
    public void Ma_hoa_roi_giai_ma_tra_lai_nguyen_ban_va_ban_ma_khong_chua_ban_ro()
    {
        var p = Protector(NewKey());
        var cipher = p.Protect(
            "https://hooks.slack.com/services/T0/B0/TOKEN",
            NotificationSecretPurposes.Url
        );

        Assert.StartsWith("v1.", cipher);
        Assert.DoesNotContain("slack", cipher);
        Assert.DoesNotContain("TOKEN", cipher);
        Assert.Equal(
            "https://hooks.slack.com/services/T0/B0/TOKEN",
            p.Unprotect(cipher, NotificationSecretPurposes.Url)
        );
    }

    [Fact]
    public void Moi_lan_ma_hoa_cho_ban_ma_khac_nhau()
    {
        var p = Protector(NewKey());
        Assert.NotEqual(p.Protect("x", "url"), p.Protect("x", "url"));
    }

    [Fact]
    public void Khac_purpose_khac_khoa_hoac_ban_ma_bi_sua_deu_loi_mat_ma()
    {
        var key = NewKey();
        var p = Protector(key);
        var cipher = p.Protect("secret-value", NotificationSecretPurposes.Secret);

        Assert.Throws<AuthenticationTagMismatchException>(() =>
            p.Unprotect(cipher, NotificationSecretPurposes.Url)
        );
        Assert.ThrowsAny<CryptographicException>(() =>
            Protector(NewKey()).Unprotect(cipher, NotificationSecretPurposes.Secret)
        );

        var bytes = Convert.FromBase64String(cipher[3..]);
        bytes[^1] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() =>
            p.Unprotect("v1." + Convert.ToBase64String(bytes), NotificationSecretPurposes.Secret)
        );
        Assert.ThrowsAny<CryptographicException>(() =>
            p.Unprotect("plain-text", NotificationSecretPurposes.Secret)
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!!")]
    [InlineData("c2hvcnQ=")] // base64 hợp lệ nhưng không đủ 32 byte
    public void Thieu_hoac_sai_khoa_thi_chua_cau_hinh_va_khong_ma_hoa_duoc(string? key)
    {
        var p = Protector(key);
        Assert.False(p.IsConfigured);
        Assert.Throws<NotificationsNotConfiguredException>(() => p.Protect("x", "url"));
        Assert.Throws<NotificationsNotConfiguredException>(() => p.Unprotect("v1.AAAA", "url"));
    }
}
