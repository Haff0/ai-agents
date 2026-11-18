using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Leasing;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.Events;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Leasing;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Notifications;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Tests.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Notifications;

/// <summary>
/// Plan 020 phase 2: đổi trạng thái WorkRequest ghi hàng thông báo CÙNG transaction, đúng một sự kiện cho mỗi subscription
/// khớp, ở mọi đường chốt trạng thái cuối (Worker, API huỷ, DLQ, reaper), và lỗi thông báo không ảnh hưởng request.
/// </summary>
public class NotificationFlowTests
{
    private static RunWorkRequestHandler Handler(
        NotificationRig rig,
        AppDbContext db,
        INotificationOutbox? outbox = null,
        IWorkRepository? repo = null
    ) =>
        new(
            repo ?? new WorkRepository(db),
            new RunCancellationRegistry(),
            leases: null,
            lease: new LeaseOptions { OwnerId = "worker-A" },
            time: rig.Time,
            notifications: outbox ?? rig.NewOutbox(db)
        );

    private static Task<string> Done(WorkRequest _, CancellationToken __) =>
        Task.FromResult("all good");

    private static Task<string> Boom(WorkRequest _, CancellationToken __) =>
        throw new InvalidOperationException("boom");

    [Fact]
    public async Task Hoan_thanh_tao_dung_mot_thong_bao_cho_moi_subscription_khop_cung_EventId()
    {
        var rig = new NotificationRig();
        var other = Guid.NewGuid();
        var (tenantWide, _) = await rig.AddSubscriptionAsync(url: "https://hooks.example.com/a");
        var (projectOnly, _) = await rig.AddSubscriptionAsync(
            url: "https://hooks.example.com/b",
            projectId: DefaultIds.ProjectId
        );
        await rig.AddSubscriptionAsync(
            url: "https://hooks.example.com/c",
            events: new[] { NotificationEventType.WorkRequestFailed }
        );
        await rig.AddSubscriptionAsync(url: "https://hooks.example.com/d", projectId: other);
        await rig.AddSubscriptionAsync(
            url: "https://hooks.example.com/e",
            tenantId: Guid.NewGuid()
        );
        var request = await rig.AddRequestAsync(description: "SENSITIVE: diff --git a/secret.cs");

        await using (var db = rig.NewDb())
        {
            var status = await Handler(rig, db).HandleAsync(request.Id, Done, default);
            Assert.Equal(WorkRequestStatus.Completed, status);
        }

        var rows = await rig.DeliveriesAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(
            new[] { tenantWide.Id, projectOnly.Id }.OrderBy(x => x),
            rows.Select(r => r.SubscriptionId).OrderBy(x => x)
        );
        Assert.Single(rows.Select(r => r.EventId).Distinct()); // một sự kiện = một EventId cho mọi subscription
        Assert.All(
            rows,
            r =>
            {
                Assert.Equal(NotificationDeliveryStatus.Pending, r.Status);
                Assert.Equal("WorkRequestCompleted", r.EventType);
                Assert.Equal(request.Id, r.WorkRequestId);
                Assert.Equal(DefaultIds.TenantId, r.TenantId);
                Assert.Equal(0, r.Attempts);
                // Payload chỉ có id/trạng thái/liên kết: không có mô tả, diff, kết quả của AI.
                Assert.DoesNotContain("SENSITIVE", r.Payload);
                Assert.DoesNotContain("diff --git", r.Payload);
                Assert.DoesNotContain("all good", r.Payload);
            }
        );

        var evt = NotificationEvent.FromJson(rows[0].Payload)!;
        Assert.Equal(1, evt.SchemaVersion);
        Assert.Equal(rows[0].EventId, evt.EventId);
        Assert.Equal("WorkRequestCompleted", evt.Type);
        Assert.Equal(request.Id, evt.WorkRequest.Id);
        Assert.Equal("Completed", evt.WorkRequest.Status);
        Assert.Equal($"/api/work-requests/{request.Id:D}", evt.WorkRequest.Link);
        Assert.Equal(DefaultIds.ProjectId, evt.ProjectId);
    }

    [Fact]
    public async Task Link_tuyet_doi_khi_cau_hinh_PublicBaseUrl_va_tieu_de_dai_bi_cat()
    {
        var rig = new NotificationRig(o =>
        {
            o.PublicBaseUrl = "https://hrm.example.com/";
            o.MaxTitleLength = 40;
        });
        await rig.AddSubscriptionAsync();
        var request = await rig.AddRequestAsync(title: new string('x', 300));

        var rows = await rig.NotifyAsync(request);

        var evt = NotificationEvent.FromJson(Assert.Single(rows).Payload)!;
        Assert.Equal(
            $"https://hrm.example.com/api/work-requests/{request.Id:D}",
            evt.WorkRequest.Link
        );
        Assert.Equal(40, evt.WorkRequest.Title.Length);
        Assert.EndsWith("...", evt.WorkRequest.Title);
    }

    [Fact]
    public async Task Hang_thong_bao_chi_duoc_luu_khi_repository_luu_thay_doi_trang_thai()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();
        var request = await rig.AddRequestAsync(running: true);

        // Chưa lưu: giống transaction nghiệp vụ bị huỷ → không có gì được phát.
        await using (var db = rig.NewDb())
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == request.Id);
            w.MarkCompleted("ok");
            await rig.NewOutbox(db)
                .EnqueueAsync(NotificationEventType.WorkRequestCompleted, w, "c", default);
        }
        Assert.Empty(await rig.DeliveriesAsync());

        // Xung đột đồng thời: Worker khác đã đổi request nên lần lưu hỏng và request KHÔNG bị ghi đè thành Completed.
        // (Việc "hàng thông báo cũng không được ghi" dựa vào transaction của DB quan hệ — provider InMemory không có
        // rollback — nên được kiểm chứng ở Integration/NotificationPostgresIntegrationTests.)
        await using (var stale = rig.NewDb())
        {
            var w = await stale.WorkRequests.SingleAsync(x => x.Id == request.Id);
            await using (var rival = rig.NewDb())
            {
                var theirs = await rival.WorkRequests.SingleAsync(x => x.Id == request.Id);
                theirs.RequestCancel();
                await rival.SaveChangesAsync();
            }

            w.MarkCompleted("ok");
            await rig.NewOutbox(stale)
                .EnqueueAsync(NotificationEventType.WorkRequestCompleted, w, "c", default);
            await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
                new WorkRepository(stale).UpdateAsync(w, default)
            );
        }
        await using (var check = rig.NewDb())
            Assert.Equal(
                WorkRequestStatus.Cancelling,
                (
                    await check.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == request.Id)
                ).Status
            );

        // Lưu thành công: trạng thái và hàng thông báo cùng xuất hiện.
        await using (var cleanup = rig.NewDb())
        {
            cleanup.NotificationDeliveries.RemoveRange(cleanup.NotificationDeliveries); // bỏ vết do InMemory không rollback
            await cleanup.SaveChangesAsync();
        }
        var fresh = await rig.AddRequestAsync(running: true);
        await using (var db = rig.NewDb())
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == fresh.Id);
            w.MarkCompleted("ok");
            await rig.NewOutbox(db)
                .EnqueueAsync(NotificationEventType.WorkRequestCompleted, w, "c", default);
            await new WorkRepository(db).UpdateAsync(w, default);
        }
        Assert.Single(await rig.DeliveriesAsync());
        await using var verify = rig.NewDb();
        Assert.Equal(
            WorkRequestStatus.Completed,
            (await verify.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == fresh.Id)).Status
        );
    }

    [Fact]
    public async Task Run_that_bai_tao_thong_bao_Failed()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();
        var request = await rig.AddRequestAsync();

        await using (var db = rig.NewDb())
        {
            var status = await Handler(rig, db).HandleAsync(request.Id, Boom, default);
            Assert.Equal(WorkRequestStatus.Failed, status);
        }

        var row = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal("WorkRequestFailed", row.EventType);
        Assert.Equal("Failed", NotificationEvent.FromJson(row.Payload)!.WorkRequest.Status);
        Assert.DoesNotContain("boom", row.Payload); // lý do lỗi (có thể chứa dữ liệu nhạy cảm) không rời hệ thống
    }

    [Fact]
    public async Task Message_vao_DLQ_danh_dau_Failed_va_thong_bao_dung_mot_lan()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();
        var request = await rig.AddRequestAsync();

        await using (var db = rig.NewDb())
        {
            var handler = Handler(rig, db);
            await handler.FailAsync(request.Id, "Dead-lettered: permanent");
            await handler.FailAsync(request.Id, "Dead-lettered: again"); // đã ở trạng thái cuối: bỏ qua
        }

        var row = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal("WorkRequestFailed", row.EventType);
    }

    [Fact]
    public async Task Huy_request_dang_cho_thong_bao_ngay_con_dang_chay_thi_cho_Worker_chot()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();
        var queued = await rig.AddRequestAsync();
        var running = await rig.AddRequestAsync(running: true);

        await using (var db = rig.NewDb())
        {
            var cancel = new CancelWorkRequestHandler(
                new WorkRepository(db),
                new EfEventOutbox(db, rig.Time),
                rig.NewOutbox(db)
            );
            Assert.Equal(
                LifecycleOutcome.Ok,
                (await cancel.HandleAsync(queued.Id, "api-1", default)).Outcome
            );
        }

        var first = Assert.Single(await rig.DeliveriesAsync());
        Assert.Equal("WorkRequestCancelled", first.EventType);
        Assert.Equal(queued.Id, first.WorkRequestId);
        Assert.Equal("api-1", NotificationEvent.FromJson(first.Payload)!.CorrelationId);

        // Request đang chạy chuyển sang Cancelling: CHƯA có thông báo (chưa phải trạng thái cuối).
        await using (var db = rig.NewDb())
        {
            var cancel = new CancelWorkRequestHandler(
                new WorkRepository(db),
                new EfEventOutbox(db, rig.Time),
                rig.NewOutbox(db)
            );
            Assert.Equal(
                LifecycleOutcome.Ok,
                (await cancel.HandleAsync(running.Id, "api-2", default)).Outcome
            );
        }
        Assert.Single(await rig.DeliveriesAsync());

        // Không có Worker nào giữ run: sự kiện huỷ chốt Cancelled → thông báo xuất hiện.
        await using (var db = rig.NewDb())
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == running.Id);
            Assert.Equal(WorkRequestStatus.Cancelling, w.Status);
            // lease đã hết hạn nên worker nào cũng được chốt
            rig.Time.Advance(TimeSpan.FromMinutes(5));
            var handle = new HandleCancelRequestedHandler(
                new RunCancellationRegistry(),
                new WorkRepository(db),
                rig.Time,
                rig.NewOutbox(db)
            );
            await handle.HandleAsync(running.Id, default);
        }

        var all = await rig.DeliveriesAsync();
        Assert.Equal(2, all.Count);
        Assert.Contains(
            all,
            r => r.WorkRequestId == running.Id && r.EventType == "WorkRequestCancelled"
        );
    }

    [Fact]
    public async Task Xung_dot_khi_chot_trang_thai_cuoi_van_chi_ghi_dung_mot_bo_thong_bao()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();
        var request = await rig.AddRequestAsync();

        var calls = 0;
        var state = new WorkMessageProcessorTests.FlakyState
        {
            AfterGet = async () =>
            {
                // Lần đọc thứ 2 (đầu tiên trong FinishAsync): API huỷ request ngay sau khi Worker đọc → lần lưu đầu xung đột.
                if (Interlocked.Increment(ref calls) != 2)
                    return;
                await using var rival = rig.NewDb();
                var w = await rival.WorkRequests.SingleAsync(x => x.Id == request.Id);
                w.RequestCancel();
                await rival.SaveChangesAsync();
            },
        };

        await using (var db = rig.NewDb())
        {
            var repo = new WorkMessageProcessorTests.FlakyRepository(new WorkRepository(db), state);
            var status = await Handler(rig, db, repo: repo).HandleAsync(request.Id, Done, default);
            Assert.Equal(WorkRequestStatus.Cancelled, status);
        }

        // Trạng thái cuối thật là Cancelled nên đúng một thông báo Cancelled. (Hàng "Completed" của lần lưu hỏng bị
        // transaction của DB quan hệ rollback; InMemory không rollback nên chỉ xác nhận chính xác ở Postgres.)
        var rows = await rig.DeliveriesAsync();
        Assert.Single(rows, r => r.EventType == "WorkRequestCancelled");
        Assert.DoesNotContain(rows, r => r.EventType == "WorkRequestFailed");
    }

    [Fact]
    public async Task Loi_ha_tang_thong_bao_khong_lam_hong_viec_doi_trang_thai_request()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();
        var request = await rig.AddRequestAsync();

        // Outbox dùng một context đã bị huỷ: mọi truy vấn subscription đều ném lỗi.
        var broken = rig.NewDb();
        await broken.DisposeAsync();

        await using (var db = rig.NewDb())
        {
            var handler = Handler(rig, db, outbox: rig.NewOutbox(broken));
            var status = await handler.HandleAsync(request.Id, Done, default);
            Assert.Equal(WorkRequestStatus.Completed, status);
        }

        Assert.Empty(await rig.DeliveriesAsync());
        await using var verify = rig.NewDb();
        Assert.Equal(
            WorkRequestStatus.Completed,
            (await verify.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == request.Id)).Status
        );
    }

    [Fact]
    public async Task Reaper_chot_Failed_va_Cancelled_cung_thong_bao_con_Requeued_thi_khong()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(rig.DbName));
        services.AddSingleton<TimeProvider>(rig.Time);
        services.AddSingleton(rig.Options);
        services.AddScoped<IEventOutbox>(sp => new EfEventOutbox(
            sp.GetRequiredService<AppDbContext>(),
            rig.Time
        ));
        services.AddScoped<INotificationOutbox>(sp => new EfNotificationOutbox(
            sp.GetRequiredService<AppDbContext>(),
            rig.Options,
            rig.Time
        ));
        await using var sp = services.BuildServiceProvider();
        var store = new WorkLeaseStore(sp.GetRequiredService<IServiceScopeFactory>(), rig.Time);

        var exhausted = await rig.AddRequestAsync(running: true); // Attempts=1, lease hết hạn → Failed khi maxAttempts=1
        var cancelling = await rig.AddRequestAsync(running: true);
        await using (var db = rig.NewDb())
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == cancelling.Id);
            w.RequestCancel();
            await db.SaveChangesAsync();
        }

        rig.Time.Advance(TimeSpan.FromMinutes(10));
        var reclaimed = await store.ReclaimExpiredAsync(maxAttempts: 1, batchSize: 10, default);

        Assert.Equal(2, reclaimed.Count);
        var rows = await rig.DeliveriesAsync();
        Assert.Equal(2, rows.Count);
        Assert.Contains(
            rows,
            r => r.WorkRequestId == exhausted.Id && r.EventType == "WorkRequestFailed"
        );
        Assert.Contains(
            rows,
            r => r.WorkRequestId == cancelling.Id && r.EventType == "WorkRequestCancelled"
        );
        Assert.All(
            rows,
            r => Assert.Equal("lease-reaper", NotificationEvent.FromJson(r.Payload)!.CorrelationId)
        );

        // Request còn lượt chạy: đưa về Queued, KHÔNG phải trạng thái cuối nên không thông báo.
        var requeueable = await rig.AddRequestAsync(running: true);
        rig.Time.Advance(TimeSpan.FromMinutes(10));
        var again = await store.ReclaimExpiredAsync(maxAttempts: 3, batchSize: 10, default);
        Assert.Contains(
            again,
            r => r.WorkRequestId == requeueable.Id && r.Outcome == LeaseExpiryOutcome.Requeued
        );
        Assert.Equal(2, (await rig.DeliveriesAsync()).Count);
    }

    [Fact]
    public async Task Moi_trang_thai_cuoi_cua_lan_chay_sau_khi_retry_la_mot_su_kien_moi()
    {
        var rig = new NotificationRig();
        await rig.AddSubscriptionAsync();
        var request = await rig.AddRequestAsync();

        await using (var db = rig.NewDb())
            await Handler(rig, db).HandleAsync(request.Id, Boom, default);

        await using (var db = rig.NewDb())
        {
            var retry = new RetryWorkRequestHandler(
                new WorkRepository(db),
                new EfEventOutbox(db, rig.Time)
            );
            Assert.Equal(
                LifecycleOutcome.Ok,
                (await retry.HandleAsync(request.Id, RetryMode.Requeue, "c", default)).Outcome
            );
        }

        await using (var db = rig.NewDb())
            await Handler(rig, db).HandleAsync(request.Id, Done, default);

        var rows = await rig.DeliveriesAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, rows.Select(r => r.EventId).Distinct().Count()); // EventId khác nhau: bên nhận không coi là trùng
        Assert.Equal(
            new[] { "WorkRequestCompleted", "WorkRequestFailed" },
            rows.Select(r => r.EventType).OrderBy(x => x)
        );
    }
}
