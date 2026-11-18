using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Contracts.Events;
using Hrm.Contracts.Notifications;
using Hrm.Domain.Notifications;
using Hrm.Infrastructure.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Notifications;

/// <summary>
/// Plan 020 phase 2: dispatcher gửi, ký HMAC, retry theo backoff, dead-letter, nhận hàng không trùng và không mất sự kiện
/// khi tiến trình chết giữa chừng. Receiver là HttpMessageHandler giả; thời gian do test điều khiển.
/// </summary>
public class NotificationDispatchTests
{
    private static async Task<(
        NotificationRig Rig,
        NotificationSubscription Sub,
        string? Secret,
        NotificationDelivery Delivery
    )> SeedWebhookAsync(Action<NotificationOptions>? tweak = null)
    {
        var rig = new NotificationRig(tweak);
        var (sub, secret) = await rig.AddSubscriptionAsync();
        var request = await rig.AddRequestAsync(title: "Add health endpoint");
        var delivery = Assert.Single(await rig.NotifyAsync(request));
        return (rig, sub, secret, delivery);
    }

    private static async Task<NotificationProcessResult?> ProcessAsync(
        NotificationRig rig,
        INotificationSender? sender = null
    )
    {
        await using var db = rig.NewDb();
        return await rig.NewProcessor(db, sender).ProcessNextAsync(default);
    }

    [Fact]
    public async Task Gui_thanh_cong_danh_dau_Delivered_kem_header_va_chu_ky_verify_duoc_bang_secret()
    {
        var (rig, _, secret, delivery) = await SeedWebhookAsync();

        var result = await ProcessAsync(rig);

        Assert.NotNull(result);
        Assert.Equal(NotificationDeliveryStatus.Delivered, result!.Status);
        var saved = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.Delivered, saved.Status);
        Assert.Equal(1, saved.Attempts);
        Assert.Equal(200, saved.LastStatusCode);
        Assert.Null(saved.LastError);
        Assert.NotNull(saved.CompletedUtc);

        var call = Assert.Single(rig.Handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://hooks.example.com/in", call.Url.AbsoluteUri);
        Assert.StartsWith("application/json", call.Header("Content-Type"));
        Assert.Equal(delivery.EventId.ToString("D"), call.Header(WebhookSignature.EventIdHeader));
        Assert.Equal("WorkRequestCompleted", call.Header(WebhookSignature.EventTypeHeader));
        Assert.Equal(delivery.Id.ToString("D"), call.Header(WebhookSignature.DeliveryIdHeader));
        Assert.StartsWith("Hrm-Notifications/", call.Header("User-Agent"));

        // Body là đúng payload đã chụp lúc phát sinh; bên nhận verify được bằng secret + timestamp trong header.
        Assert.Equal(delivery.Payload, call.BodyText);
        var evt = NotificationEvent.FromJson(call.BodyText)!;
        Assert.Equal(delivery.EventId, evt.EventId);
        Assert.True(
            WebhookSignature.Verify(
                secret!,
                call.Header(WebhookSignature.TimestampHeader),
                call.Header(WebhookSignature.SignatureHeader),
                call.Body,
                rig.Time.GetUtcNow()
            )
        );
        Assert.False(
            WebhookSignature.Verify(
                "whsec_wrong",
                call.Header(WebhookSignature.TimestampHeader),
                call.Header(WebhookSignature.SignatureHeader),
                call.Body,
                rig.Time.GetUtcNow()
            )
        );
    }

    [Fact]
    public async Task Chong_replay_cung_noi_dung_gui_lai_o_thoi_diem_khac_thi_chu_ky_khac_va_ban_cu_het_han()
    {
        var (rig, _, secret, delivery) = await SeedWebhookAsync();
        rig.Handler.Always(HttpStatusCode.InternalServerError);

        await ProcessAsync(rig); // lần 1: 500
        var next = (await rig.DeliveryAsync(delivery.Id)).NextAttemptUtc;
        rig.Time.Advance(next - rig.Time.GetUtcNow().UtcDateTime);
        await ProcessAsync(rig); // lần 2: 500

        var calls = rig.Handler.Calls;
        Assert.Equal(2, calls.Count);
        Assert.Equal(calls[0].BodyText, calls[1].BodyText); // cùng nội dung (cùng eventId) giữa các lần thử
        Assert.NotEqual(
            calls[0].Header(WebhookSignature.TimestampHeader),
            calls[1].Header(WebhookSignature.TimestampHeader)
        );
        Assert.NotEqual(
            calls[0].Header(WebhookSignature.SignatureHeader),
            calls[1].Header(WebhookSignature.SignatureHeader)
        );

        // Kẻ chặn bắt phát lại bản đầu sau 10 phút: timestamp quá cũ nên bị bên nhận từ chối.
        var replayAt = rig.Time.GetUtcNow().AddMinutes(10);
        Assert.False(
            WebhookSignature.Verify(
                secret!,
                calls[0].Header(WebhookSignature.TimestampHeader),
                calls[0].Header(WebhookSignature.SignatureHeader),
                calls[0].Body,
                replayAt
            )
        );
    }

    [Fact]
    public async Task Loi_5xx_thu_lai_theo_backoff_dung_so_lan_roi_DeadLetter()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync(); // MaxAttempts=4, base 10s, jitter 1.0
        rig.Handler.Always(HttpStatusCode.InternalServerError);
        var waits = new List<TimeSpan>();

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var result = await ProcessAsync(rig);
            Assert.NotNull(result);
            var row = await rig.DeliveryAsync(delivery.Id);
            Assert.Equal(attempt, row.Attempts);
            Assert.Equal(500, row.LastStatusCode);

            if (attempt < 4)
            {
                Assert.Equal(NotificationDeliveryStatus.Pending, row.Status);
                waits.Add(row.NextAttemptUtc - rig.Time.GetUtcNow().UtcDateTime);

                // Chưa tới hạn: dispatcher không động tới hàng này.
                Assert.Null(await ProcessAsync(rig));
                rig.Time.Advance(waits[^1]);
            }
            else
            {
                Assert.Equal(NotificationDeliveryStatus.DeadLetter, row.Status);
                Assert.Contains("Gave up after 4 attempts", row.LastError);
                Assert.NotNull(row.CompletedUtc);
            }
        }

        Assert.Equal(new[] { 10.0, 20.0, 40.0 }, waits.Select(w => w.TotalSeconds));
        Assert.Equal(4, rig.Handler.Calls.Count);

        // Đã vào dead-letter: không bao giờ được nhận lại, kể cả khi thời gian trôi qua.
        rig.Time.Advance(TimeSpan.FromDays(1));
        Assert.Null(await ProcessAsync(rig));
        Assert.Equal(4, rig.Handler.Calls.Count);
    }

    [Fact]
    public async Task Jitter_rut_ngan_backoff_trong_khoang_50_den_100_phan_tram()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();
        rig.Handler.Always(HttpStatusCode.BadGateway);

        await using (var db = rig.NewDb())
            await rig.NewProcessor(db, jitter: () => 0.0).ProcessNextAsync(default);

        var row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(5.0, (row.NextAttemptUtc - rig.Time.GetUtcNow().UtcDateTime).TotalSeconds); // 10s * 0.5
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    [InlineData(HttpStatusCode.Found)] // redirect không được theo
    [InlineData(HttpStatusCode.MovedPermanently)]
    public async Task Loi_vinh_vien_4xx_va_redirect_vao_DeadLetter_ngay_o_lan_dau(
        HttpStatusCode status
    )
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();
        rig.Handler.Always(status);

        await ProcessAsync(rig);

        var row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.DeadLetter, row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Equal((int)status, row.LastStatusCode);
        Assert.Single(rig.Handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Loi_tam_thoi_408_429_5xx_duoc_thu_lai(HttpStatusCode status)
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();
        rig.Handler.Always(status);

        await ProcessAsync(rig);

        var row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.Pending, row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Null(row.ClaimedUntilUtc);
        Assert.True(row.NextAttemptUtc > rig.Time.GetUtcNow().UtcDateTime);
    }

    [Fact]
    public async Task Ton_trong_Retry_After_nhung_khong_vuot_tran_backoff()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();
        rig.Handler.Responder = (_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
            return Task.FromResult(response);
        };

        await ProcessAsync(rig);
        var row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(600.0, (row.NextAttemptUtc - rig.Time.GetUtcNow().UtcDateTime).TotalSeconds);

        // Retry-After quá lớn bị chặn bởi MaxBackoffSeconds.
        var (rig2, _, _, delivery2) = await SeedWebhookAsync(o => o.MaxBackoffSeconds = 120);
        rig2.Handler.Responder = (_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(5));
            return Task.FromResult(response);
        };
        await ProcessAsync(rig2);
        var row2 = await rig2.DeliveryAsync(delivery2.Id);
        Assert.Equal(120.0, (row2.NextAttemptUtc - rig2.Time.GetUtcNow().UtcDateTime).TotalSeconds);
    }

    [Fact]
    public async Task Loi_mang_va_timeout_la_tam_thoi_va_loi_receiver_khong_lam_ngoai_le_thoat_ra()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync(o => o.RequestTimeoutSeconds = 1);

        rig.Handler.Responder = (_, _) => throw new HttpRequestException("connection refused");
        await ProcessAsync(rig);
        var row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.Pending, row.Status);
        Assert.Contains("Network error", row.LastError);

        rig.Time.Advance(TimeSpan.FromMinutes(5));
        rig.Handler.Responder = async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct); // receiver treo: bị cắt sau RequestTimeoutSeconds
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        await ProcessAsync(rig);
        row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.Pending, row.Status);
        Assert.Equal(2, row.Attempts);
        Assert.Contains("Timed out", row.LastError);
    }

    [Fact]
    public async Task Tien_trinh_chet_giua_chung_khong_mat_su_kien_hang_duoc_nhan_lai_sau_khi_claim_het_han()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();

        // Dispatcher A nhận hàng rồi "chết" ngay khi đang gửi (không bao giờ ghi kết quả).
        var stuck = new TaskCompletionSource<SendResult>();
        var dying = new ScriptedSender { Behavior = (_, _, _) => stuck.Task };
        await using var dbA = rig.NewDb();
        var crashed = rig.NewProcessor(dbA, dying).ProcessNextAsync(default);
        for (
            var i = 0;
            i < 300 && (await rig.DeliveryAsync(delivery.Id)).ClaimedUntilUtc is null;
            i++
        )
            await Task.Delay(10);

        // Hàng đang bị giữ: dispatcher khác không nhận trùng, kể cả sau khi tới hạn thử lại.
        var claimed = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(1, claimed.Attempts);
        Assert.NotNull(claimed.ClaimedUntilUtc);
        Assert.Null(await ProcessAsync(rig));
        Assert.Empty(rig.Handler.Calls);

        // Claim hết hạn: dispatcher B nhận lại và gửi — sự kiện không mất.
        rig.Time.Advance(rig.Options.ClaimDuration + TimeSpan.FromSeconds(1));
        var recovered = await ProcessAsync(rig);
        Assert.Equal(NotificationDeliveryStatus.Delivered, recovered!.Status);
        Assert.Equal(2, recovered.Attempts);
        Assert.Single(rig.Handler.Calls);

        // A "sống lại" muộn với kết quả lỗi: kết quả cũ không được ghi đè lên kết quả của B.
        stuck.SetResult(SendResult.Retry("late failure"));
        await crashed;
        var final = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.Delivered, final.Status);
        Assert.Null(final.LastError);
    }

    [Fact]
    public async Task Nhieu_dispatcher_song_song_moi_hang_chi_duoc_gui_dung_mot_lan()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();
        for (var i = 0; i < 6; i++)
            await rig.NotifyAsync(await rig.AddRequestAsync(title: $"r{i}"));
        Assert.Equal(6, (await rig.DeliveriesAsync()).Count);

        var sender = new ScriptedSender
        {
            Behavior = async (_, _, _) =>
            {
                await Task.Delay(5);
                return SendResult.Delivered(200);
            },
        };

        async Task Loop()
        {
            while (true)
            {
                await using var db = rig.NewDb();
                if (await rig.NewProcessor(db, sender).ProcessNextAsync(default) is null)
                    return;
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(Loop)));

        var rows = await rig.DeliveriesAsync();
        Assert.All(
            rows,
            r =>
            {
                Assert.Equal(NotificationDeliveryStatus.Delivered, r.Status);
                Assert.Equal(1, r.Attempts); // không hàng nào bị nhận hai lần
            }
        );
        Assert.Equal(6, sender.Calls);
    }

    [Fact]
    public async Task Subscription_bi_xoa_thi_hang_cho_gui_bi_huy_khong_goi_ra_ngoai()
    {
        var (rig, sub, _, delivery) = await SeedWebhookAsync();
        await using (var db = rig.NewDb())
        {
            db.NotificationSubscriptions.Remove(
                await db.NotificationSubscriptions.SingleAsync(x => x.Id == sub.Id)
            );
            await db.SaveChangesAsync();
        }

        var result = await ProcessAsync(rig);

        // Hàng không còn subscription nên bị huỷ và dispatcher đi tiếp (không còn hàng nào để nhận).
        Assert.Null(result);
        var row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.Cancelled, row.Status);
        Assert.Empty(rig.Handler.Calls);
    }

    [Fact]
    public async Task Hang_bi_nhan_du_so_lan_ma_khong_co_ket_qua_thi_vao_DeadLetter_thay_vi_xoay_vong()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();
        await using (var db = rig.NewDb())
        {
            var row = await db.NotificationDeliveries.SingleAsync(x => x.Id == delivery.Id);
            for (var i = 0; i < rig.Options.EffectiveMaxAttempts; i++)
                row.Claim(rig.Time.GetUtcNow().UtcDateTime, TimeSpan.FromSeconds(1));
            await db.SaveChangesAsync();
        }
        rig.Time.Advance(TimeSpan.FromMinutes(1));

        Assert.Null(await ProcessAsync(rig));

        var saved = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.DeadLetter, saved.Status);
        Assert.Contains("no result was recorded", saved.LastError);
        Assert.Empty(rig.Handler.Calls);
    }

    [Fact]
    public async Task Tat_em_nha_claim_va_khong_tinh_lan_thu()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();
        using var shutdown = new CancellationTokenSource();
        var sender = new ScriptedSender
        {
            Behavior = (_, _, ct) =>
            {
                shutdown.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(SendResult.Delivered(200));
            },
        };

        await using (var db = rig.NewDb())
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                rig.NewProcessor(db, sender).ProcessNextAsync(shutdown.Token)
            );

        var row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.Pending, row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.ClaimedUntilUtc);

        // Worker kế tiếp nhận được ngay, không phải chờ claim hết hạn.
        Assert.Equal(NotificationDeliveryStatus.Delivered, (await ProcessAsync(rig))!.Status);
    }

    [Fact]
    public async Task Sender_nem_ngoai_le_la_coi_nhu_loi_tam_thoi_khong_mat_su_kien()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();
        var sender = new ScriptedSender
        {
            Behavior = (_, _, _) => throw new InvalidOperationException("bug"),
        };

        var result = await ProcessAsync(rig, sender);

        Assert.Equal(NotificationDeliveryStatus.Pending, result!.Status);
        Assert.Contains(
            "Unexpected sender error",
            (await rig.DeliveryAsync(delivery.Id)).LastError
        );
    }

    [Fact]
    public async Task Allowlist_siet_lai_sau_khi_dang_ky_thi_hang_bi_loai_khong_goi_ra_ngoai()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();
        rig.Options.AllowedHosts.Add("only.example.org");

        await ProcessAsync(rig);

        var row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.DeadLetter, row.Status);
        Assert.Contains("no longer allowed", row.LastError);
        Assert.Empty(rig.Handler.Calls);
    }

    [Fact]
    public async Task Body_vuot_gioi_han_kich_thuoc_bi_loai_khong_gui()
    {
        var rig = new NotificationRig(o =>
        {
            o.MaxPayloadBytes = 512;
            o.MaxTitleLength = 5000;
        });
        await rig.AddSubscriptionAsync();
        var delivery = Assert.Single(
            await rig.NotifyAsync(await rig.AddRequestAsync(title: new string('t', 2000)))
        );

        await ProcessAsync(rig);

        var row = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.DeadLetter, row.Status);
        Assert.Contains("byte limit", row.LastError);
        Assert.Empty(rig.Handler.Calls);
    }

    [Fact]
    public async Task Doi_khoa_ma_hoa_thi_vao_DeadLetter_con_thieu_khoa_thi_thu_lai_cho_van_hanh_sua()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();

        // Khoá khác: giá trị đã lưu không giải mã được → lỗi vĩnh viễn, nêu rõ nguyên nhân.
        var otherKey = new AesGcmNotificationSecretProtector(
            new NotificationOptions
            {
                SecretKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            }
        );
        await using (var db = rig.NewDb())
            await rig.NewProcessor(db, rig.NewSender(otherKey)).ProcessNextAsync(default);
        var dead = await rig.DeliveryAsync(delivery.Id);
        Assert.Equal(NotificationDeliveryStatus.DeadLetter, dead.Status);
        Assert.Contains("cannot be decrypted", dead.LastError);

        // Thiếu khoá cấu hình: không phải lỗi của dữ liệu → thử lại (có backoff) thay vì mất thông báo.
        var (rig2, _, _, delivery2) = await SeedWebhookAsync();
        var unconfigured = new AesGcmNotificationSecretProtector(new NotificationOptions());
        await using (var db = rig2.NewDb())
            await rig2.NewProcessor(db, rig2.NewSender(unconfigured)).ProcessNextAsync(default);
        var pending = await rig2.DeliveryAsync(delivery2.Id);
        Assert.Equal(NotificationDeliveryStatus.Pending, pending.Status);
        Assert.Contains("SecretKey", pending.LastError);
        Assert.Empty(rig2.Handler.Calls);
    }

    [Fact]
    public async Task Gui_lai_thu_cong_hang_DeadLetter_dua_ve_Pending_va_duoc_gui_o_lan_ke_tiep()
    {
        var (rig, _, _, delivery) = await SeedWebhookAsync();
        rig.Handler.Always(HttpStatusCode.NotFound);
        await ProcessAsync(rig);
        Assert.Equal(
            NotificationDeliveryStatus.DeadLetter,
            (await rig.DeliveryAsync(delivery.Id)).Status
        );

        await using (var db = rig.NewDb())
        {
            var row = await db.NotificationDeliveries.SingleAsync(x => x.Id == delivery.Id);
            row.Redeliver(rig.Time.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
        }
        rig.Handler.Always(HttpStatusCode.OK);

        var result = await ProcessAsync(rig);

        Assert.Equal(NotificationDeliveryStatus.Delivered, result!.Status);
        Assert.Equal(1, result.Attempts); // đếm lại từ đầu
    }

    [Fact]
    public async Task Don_dep_chi_xoa_hang_da_o_trang_thai_cuoi_va_qua_han_luu_giu()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();
        var now = rig.Time.GetUtcNow().UtcDateTime;

        var ids = new Dictionary<string, Guid>();
        await using (var db = rig.NewDb())
        {
            NotificationDelivery Make(
                string key,
                Action<NotificationDelivery>? mutate = null,
                int ageDays = 30
            )
            {
                var d = NotificationDelivery.Create(
                    Guid.NewGuid(),
                    Hrm.Domain.Tenancy.DefaultIds.TenantId,
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    null,
                    "WorkRequestCompleted",
                    "{}",
                    now.AddDays(-ageDays)
                );
                mutate?.Invoke(d);
                ids[key] = d.Id;
                db.NotificationDeliveries.Add(d);
                return d;
            }

            Make(
                "oldDelivered",
                d =>
                {
                    d.Claim(now.AddDays(-30), TimeSpan.FromSeconds(1));
                    d.MarkDelivered(now.AddDays(-20), 200);
                }
            );
            Make(
                "oldDead",
                d =>
                {
                    d.Claim(now.AddDays(-30), TimeSpan.FromSeconds(1));
                    d.MarkDeadLetter(now.AddDays(-20), "x", 500);
                }
            );
            Make(
                "recentDelivered",
                d =>
                {
                    d.Claim(now.AddDays(-1), TimeSpan.FromSeconds(1));
                    d.MarkDelivered(now.AddDays(-1), 200);
                },
                ageDays: 1
            );
            Make("oldPending"); // còn chờ gửi: không bao giờ bị dọn dù cũ
            await db.SaveChangesAsync();
        }

        await using (var db = rig.NewDb())
            Assert.Equal(
                2,
                await NotificationDispatcher.PurgeAsync(db, now - rig.Options.Retention, default)
            );

        var left = (await rig.DeliveriesAsync()).Select(d => d.Id).ToHashSet();
        Assert.Contains(ids["recentDelivered"], left);
        Assert.Contains(ids["oldPending"], left);
        Assert.DoesNotContain(ids["oldDelivered"], left);
        Assert.DoesNotContain(ids["oldDead"], left);
    }
}

/// <summary>Định dạng tin nhắn Slack/Teams và việc Slack/Teams không ký (URL là bí mật), phase 4.</summary>
public class NotificationChannelFormatTests
{
    private static async Task<(NotificationRig Rig, NotificationDelivery Delivery)> SeedAsync(
        NotificationChannelKind kind,
        string url,
        string title = "Add health endpoint"
    )
    {
        var rig = new NotificationRig(o => o.PublicBaseUrl = "https://hrm.example.com");
        await rig.AddSubscriptionAsync(kind, url);
        var request = await rig.AddRequestAsync(
            title: title,
            description: "SECRET-BODY",
            running: true
        );
        request.MarkCompleted("done"); // thông báo mô tả trạng thái tại thời điểm phát sinh
        var delivery = Assert.Single(await rig.NotifyAsync(request));
        await using var db = rig.NewDb();
        await rig.NewProcessor(db).ProcessNextAsync(default);
        return (rig, delivery);
    }

    [Fact]
    public async Task Slack_nhan_tin_nhan_doc_duoc_voi_tom_tat_trang_thai_lien_ket_va_khong_co_chu_ky_hay_noi_dung_nhay_cam()
    {
        var (rig, delivery) = await SeedAsync(
            NotificationChannelKind.Slack,
            "https://hooks.slack.com/services/T000/B000/XXXX",
            title: "Fix <!channel> & ship"
        );

        var call = Assert.Single(rig.Handler.Calls);
        Assert.Equal("https://hooks.slack.com/services/T000/B000/XXXX", call.Url.AbsoluteUri);
        Assert.Null(call.Header(WebhookSignature.SignatureHeader)); // URL Slack là bí mật; không ký
        Assert.DoesNotContain("SECRET-BODY", call.BodyText);

        using var doc = JsonDocument.Parse(call.BodyText);
        var root = doc.RootElement;
        Assert.Equal(
            "Work request completed: Fix <!channel> & ship",
            root.GetProperty("text").GetString()
        );

        var blocks = root.GetProperty("blocks");
        var section = blocks[0].GetProperty("text").GetProperty("text").GetString()!;
        Assert.Contains("*Work request completed*", section);
        Assert.Contains("Fix &lt;!channel&gt; &amp; ship", section); // không tạo được mention/link từ tiêu đề
        Assert.DoesNotContain("<!channel>", section);

        var context = string.Join(
            "\n",
            blocks[1]
                .GetProperty("elements")
                .EnumerateArray()
                .Select(e => e.GetProperty("text").GetString())
        );
        Assert.Contains("Status: *Completed*", context);
        Assert.Contains($"`{delivery.WorkRequestId:D}`", context);
        Assert.Contains(
            $"<https://hrm.example.com/api/work-requests/{delivery.WorkRequestId:D}|Open request>",
            context
        );
    }

    [Fact]
    public async Task Teams_nhan_Adaptive_Card_trong_phong_bi_message_voi_FactSet_va_nut_mo_request()
    {
        var (rig, delivery) = await SeedAsync(
            NotificationChannelKind.Teams,
            "https://contoso.webhook.office.com/webhookb2/abc/IncomingWebhook/def"
        );

        var call = Assert.Single(rig.Handler.Calls);
        Assert.Null(call.Header(WebhookSignature.SignatureHeader));
        Assert.DoesNotContain("SECRET-BODY", call.BodyText);

        using var doc = JsonDocument.Parse(call.BodyText);
        var root = doc.RootElement;
        Assert.Equal("message", root.GetProperty("type").GetString());
        var attachment = root.GetProperty("attachments")[0];
        Assert.Equal(
            "application/vnd.microsoft.card.adaptive",
            attachment.GetProperty("contentType").GetString()
        );

        var card = attachment.GetProperty("content");
        Assert.Equal("AdaptiveCard", card.GetProperty("type").GetString());
        Assert.Equal(
            "Work request completed",
            card.GetProperty("body")[0].GetProperty("text").GetString()
        );
        Assert.Equal(
            "Add health endpoint",
            card.GetProperty("body")[1].GetProperty("text").GetString()
        );

        var facts = card.GetProperty("body")[2]
            .GetProperty("facts")
            .EnumerateArray()
            .ToDictionary(
                f => f.GetProperty("title").GetString()!,
                f => f.GetProperty("value").GetString()!
            );
        Assert.Equal("Completed", facts["Status"]);
        Assert.Equal(delivery.WorkRequestId!.Value.ToString("D"), facts["Request"]);
        Assert.Equal(delivery.EventId.ToString("D"), facts["Event"]);

        var action = card.GetProperty("actions")[0];
        Assert.Equal("Action.OpenUrl", action.GetProperty("type").GetString());
        Assert.Equal(
            $"https://hrm.example.com/api/work-requests/{delivery.WorkRequestId:D}",
            action.GetProperty("url").GetString()
        );
    }

    [Fact]
    public async Task Khong_co_PublicBaseUrl_thi_tin_nhan_khong_co_link_tuong_doi_vo_nghia()
    {
        var rig = new NotificationRig(); // PublicBaseUrl trống → link tương đối
        await rig.AddSubscriptionAsync(
            NotificationChannelKind.Slack,
            "https://hooks.slack.com/services/T/B/X"
        );
        await rig.NotifyAsync(await rig.AddRequestAsync());
        await using (var db = rig.NewDb())
            await rig.NewProcessor(db).ProcessNextAsync(default);

        var call = Assert.Single(rig.Handler.Calls);
        Assert.DoesNotContain("Open request", call.BodyText);
        Assert.DoesNotContain("/api/work-requests/", call.BodyText);
    }

    [Theory]
    [InlineData("WorkRequestCompleted", "Work request completed")]
    [InlineData("WorkRequestFailed", "Work request failed")]
    [InlineData("WorkRequestCancelled", "Work request cancelled")]
    [InlineData("ApprovalRequired", "Approval required")]
    [InlineData("BudgetExceeded", "Budget exceeded")]
    [InlineData("SomethingNew", "SomethingNew")]
    public void Tieu_de_tin_nhan_theo_loai_su_kien(string type, string expected) =>
        Assert.Equal(expected, NotificationMessageFormatter.Headline(type));

    [Fact]
    public void Webhook_gui_nguyen_payload_da_chup()
    {
        var evt = new NotificationEvent(
            1,
            Guid.NewGuid(),
            "WorkRequestFailed",
            DateTime.UtcNow,
            "c",
            Guid.NewGuid(),
            Guid.NewGuid(),
            new NotificationWorkRequestRef(Guid.NewGuid(), "t", "Failed", "/api/work-requests/x")
        );
        var json = evt.ToJson();

        Assert.Equal(
            json,
            System.Text.Encoding.UTF8.GetString(
                NotificationMessageFormatter.Build(NotificationChannelKind.Webhook, evt, json)
            )
        );
        Assert.Contains("\"schemaVersion\":1", json);
        Assert.Contains("\"eventId\":", json);
    }
}
