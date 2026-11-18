using System.Text.Json;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Tests.Routing;

namespace Hrm.Tests.Notifications;

/// <summary>Plan 020 phase 4: tài liệu và mẫu cấu hình không được lệch khỏi hợp đồng thật (khoá, header, scope).</summary>
public class NotificationDocsTests
{
    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot.Path() }.Concat(parts).ToArray()));

    [Fact]
    public void README_co_vi_du_verify_chu_ky_va_nhac_scope_thong_bao()
    {
        var readme = Read("README.md");

        Assert.Contains("plan 020", readme);
        Assert.Contains("X-Hrm-Signature", readme);
        Assert.Contains("X-Hrm-Timestamp", readme);
        Assert.Contains("hmac.compare_digest", readme); // ví dụ verify so sánh hằng thời gian
        Assert.Contains("notification:write", readme);
        Assert.Contains("Notifications__SecretKey", readme);
        Assert.Contains("documentation/integrations/notifications.md", readme);
    }

    [Fact]
    public void Tai_lieu_van_hanh_phu_het_header_sinh_ra_boi_ben_gui()
    {
        var doc = Read("documentation", "integrations", "notifications.md");

        foreach (
            var header in new[]
            {
                Hrm.Contracts.Notifications.WebhookSignature.SignatureHeader,
                Hrm.Contracts.Notifications.WebhookSignature.TimestampHeader,
                Hrm.Contracts.Notifications.WebhookSignature.EventIdHeader,
                Hrm.Contracts.Notifications.WebhookSignature.EventTypeHeader,
                Hrm.Contracts.Notifications.WebhookSignature.DeliveryIdHeader,
            }
        )
            Assert.Contains(header, doc);

        foreach (var type in Enum.GetNames<Hrm.Domain.Notifications.NotificationEventType>())
            Assert.Contains(type, doc);
        Assert.Contains("169.254.169.254", doc);
        Assert.Contains("DeadLetter", doc);
    }

    [Fact]
    public void Hrm_Api_http_co_vi_du_cho_moi_endpoint_thong_bao()
    {
        var http = Read("src", "Hrm.Api", "Hrm.Api.http");

        Assert.Contains("POST {{Hrm.Api_HostAddress}}/api/notification-subscriptions", http);
        Assert.Contains(
            "GET {{Hrm.Api_HostAddress}}/api/notification-subscriptions\n",
            http.Replace("\r\n", "\n")
        );
        Assert.Contains("/deliveries?status=DeadLetter", http);
        Assert.Contains("/redeliver", http);
        Assert.Contains("DELETE {{Hrm.Api_HostAddress}}/api/notification-subscriptions/", http);
        Assert.Contains("\"kind\": \"Slack\"", http);
        Assert.Contains("\"kind\": \"Teams\"", http);
    }

    [Fact]
    public void Mau_cau_hinh_khop_gia_tri_mac_dinh_cua_NotificationOptions_va_khong_chua_secret()
    {
        using var doc = JsonDocument.Parse(Read("src", "Hrm.Api", "appsettings.Example.json"));
        var section = doc.RootElement.GetProperty("Notifications");
        var defaults = new NotificationOptions();

        Assert.Equal("", section.GetProperty("SecretKey").GetString()); // secret thật chỉ qua biến môi trường
        Assert.Equal(
            defaults.MaxSubscriptionsPerApiKey,
            section.GetProperty("MaxSubscriptionsPerApiKey").GetInt32()
        );
        Assert.Equal(defaults.MaxPayloadBytes, section.GetProperty("MaxPayloadBytes").GetInt32());
        Assert.Equal(
            defaults.RequestTimeoutSeconds,
            section.GetProperty("RequestTimeoutSeconds").GetInt32()
        );
        Assert.Equal(defaults.MaxAttempts, section.GetProperty("MaxAttempts").GetInt32());
        Assert.Equal(
            defaults.BackoffBaseSeconds,
            section.GetProperty("BackoffBaseSeconds").GetInt32()
        );
        Assert.Equal(defaults.RetentionDays, section.GetProperty("RetentionDays").GetInt32());
    }

    [Fact]
    public void Compose_truyen_cung_khoa_ma_hoa_cho_api_va_worker_va_khong_co_gia_tri_that()
    {
        var compose = Read("docker-compose.yml");
        var occurrences =
            compose.Split("Notifications__SecretKey=${NOTIFICATIONS_SECRET_KEY:-}").Length - 1;

        Assert.Equal(2, occurrences); // hrm-api (mã hoá) và hrm-worker (giải mã) phải dùng cùng biến
    }
}
