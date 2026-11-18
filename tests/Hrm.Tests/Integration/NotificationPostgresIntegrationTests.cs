using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Notifications;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Tests.Messaging;
using Hrm.Tests.Notifications;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Tests.Integration;

/// <summary>
/// Plan 020 trên Postgres thật (HRM_TEST_POSTGRES, cần quyền CREATEDB), schema do chuỗi migration tạo ra.
/// Kiểm chứng những điều provider InMemory không chứng minh được: transaction (hàng thông báo và trạng thái request
/// cùng thành công/cùng rollback), ràng buộc duy nhất, cascade và nhận hàng có điều kiện giữa nhiều dispatcher.
/// </summary>
public class NotificationPostgresIntegrationTests
{
    private const string Env = PostgresTestDatabase.Env;

    private static NotificationOptions Options() =>
        new() { SecretKey = NotificationRig.Key, MaxAttempts = 4 };

    private static NotificationSubscription NewSubscription(
        INotificationSecretProtector p,
        DateTime now
    ) =>
        NotificationSubscription.Create(
            Guid.NewGuid(),
            DefaultIds.TenantId,
            null,
            NotificationChannelKind.Webhook,
            "pg",
            "hooks.example.com",
            p.Protect("https://hooks.example.com/in", NotificationSecretPurposes.Url),
            p.Protect("whsec_pg", NotificationSecretPurposes.Secret),
            new[]
            {
                NotificationEventType.WorkRequestCompleted,
                NotificationEventType.WorkRequestCancelled,
            },
            "tester",
            now
        );

    [IntegrationFact(Env)]
    public async Task Migration_tao_bang_rang_buoc_duy_nhat_va_cascade_khi_xoa_subscription()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var options = Options();
        var protector = new AesGcmNotificationSecretProtector(options);
        var now = DateTime.UtcNow;

        var sub = NewSubscription(protector, now);
        var eventId = Guid.NewGuid();
        await using (var db = pg.NewContext())
        {
            db.NotificationSubscriptions.Add(sub);
            db.NotificationDeliveries.Add(
                NotificationDelivery.Create(
                    Guid.NewGuid(),
                    sub.TenantId,
                    sub.Id,
                    eventId,
                    null,
                    "WorkRequestCompleted",
                    "{}",
                    now
                )
            );
            await db.SaveChangesAsync();
        }

        // (EventId, SubscriptionId) là duy nhất: không thể phát hai lần cùng một sự kiện cho một subscription.
        await using (var db = pg.NewContext())
        {
            db.NotificationDeliveries.Add(
                NotificationDelivery.Create(
                    Guid.NewGuid(),
                    sub.TenantId,
                    sub.Id,
                    eventId,
                    null,
                    "WorkRequestCompleted",
                    "{}",
                    now
                )
            );
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.IsType<PostgresException>(ex.InnerException);
        }

        // Xoá subscription kéo theo nhật ký gửi (FK cascade).
        await using (var db = pg.NewContext())
        {
            await db.NotificationSubscriptions.Where(x => x.Id == sub.Id).ExecuteDeleteAsync();
            Assert.Equal(
                0,
                await db.NotificationDeliveries.CountAsync(x => x.SubscriptionId == sub.Id)
            );
        }
    }

    [IntegrationFact(Env)]
    public async Task Trang_thai_request_va_hang_thong_bao_cung_commit_hoac_cung_rollback()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var options = Options();
        var protector = new AesGcmNotificationSecretProtector(options);
        var time = new ManualTimeProvider(new DateTimeOffset(DateTime.UtcNow, TimeSpan.Zero));

        Guid sub;
        var requestId = Guid.NewGuid();
        await using (var db = pg.NewContext())
        {
            var s = NewSubscription(protector, time.GetUtcNow().UtcDateTime);
            sub = s.Id;
            db.NotificationSubscriptions.Add(s);
            var w = new WorkRequest(requestId, "t", "d");
            w.MarkRunning("worker-A", time.GetUtcNow().UtcDateTime.AddMinutes(1));
            db.WorkRequests.Add(w);
            await db.SaveChangesAsync();
        }

        // Một bên khác (API huỷ) đổi request giữa lúc Worker đọc và lưu: lần lưu của Worker xung đột và rollback TOÀN BỘ,
        // gồm cả hàng thông báo "Completed" đã staged.
        await using (var stale = pg.NewContext())
        {
            var w = await stale.WorkRequests.SingleAsync(x => x.Id == requestId);
            await using (var rival = pg.NewContext())
            {
                var theirs = await rival.WorkRequests.SingleAsync(x => x.Id == requestId);
                theirs.RequestCancel();
                await rival.SaveChangesAsync();
            }

            w.MarkCompleted("ok");
            await new EfNotificationOutbox(stale, options, time).EnqueueAsync(
                NotificationEventType.WorkRequestCompleted,
                w,
                "c",
                default
            );
            await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
                new WorkRepository(stale).UpdateAsync(w, default)
            );
        }

        await using (var verify = pg.NewContext())
        {
            Assert.Equal(0, await verify.NotificationDeliveries.CountAsync());
            Assert.Equal(
                WorkRequestStatus.Cancelling,
                (
                    await verify.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == requestId)
                ).Status
            );
        }

        // Chốt đúng (Cancelling → Cancelled) thì trạng thái và đúng một hàng thông báo Cancelled cùng xuất hiện.
        await using (var db = pg.NewContext())
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == requestId);
            w.MarkCancelled();
            await new EfNotificationOutbox(db, options, time).EnqueueAsync(
                NotificationEventType.WorkRequestCancelled,
                w,
                "c",
                default
            );
            await new WorkRepository(db).UpdateAsync(w, default);
        }

        await using (var verify = pg.NewContext())
        {
            var row = Assert.Single(
                await verify
                    .NotificationDeliveries.AsNoTracking()
                    .Where(x => x.SubscriptionId == sub)
                    .ToListAsync()
            );
            Assert.Equal("WorkRequestCancelled", row.EventType);
            Assert.Equal(
                WorkRequestStatus.Cancelled,
                (
                    await verify.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == requestId)
                ).Status
            );
        }
    }

    [IntegrationFact(Env)]
    public async Task Bon_dispatcher_song_song_tren_postgres_moi_hang_duoc_gui_dung_mot_lan()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var options = Options();
        var protector = new AesGcmNotificationSecretProtector(options);
        var time = new ManualTimeProvider(new DateTimeOffset(DateTime.UtcNow, TimeSpan.Zero));
        var now = time.GetUtcNow().UtcDateTime;

        var sub = NewSubscription(protector, now);
        await using (var db = pg.NewContext())
        {
            db.NotificationSubscriptions.Add(sub);
            for (var i = 0; i < 40; i++)
                db.NotificationDeliveries.Add(
                    NotificationDelivery.Create(
                        Guid.NewGuid(),
                        sub.TenantId,
                        sub.Id,
                        Guid.NewGuid(),
                        null,
                        "WorkRequestCompleted",
                        "{}",
                        now
                    )
                );
            await db.SaveChangesAsync();
        }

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
                await using var db = pg.NewContext();
                var processor = new NotificationProcessor(db, sender, options, time);
                if (await processor.ProcessNextAsync(default) is null)
                    return;
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(Loop)));

        await using var verify = pg.NewContext();
        var rows = await verify.NotificationDeliveries.AsNoTracking().ToListAsync();
        Assert.Equal(40, rows.Count);
        Assert.All(
            rows,
            r =>
            {
                Assert.Equal(NotificationDeliveryStatus.Delivered, r.Status);
                Assert.Equal(1, r.Attempts);
            }
        );
        Assert.Equal(40, sender.Calls);
    }
}
