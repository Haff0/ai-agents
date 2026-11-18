using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Leasing;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Leasing;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Messaging;

public class WorkRequestLeaseDomainTests
{
    private static readonly DateTime T0 = new(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Nhan_viec_ghi_chu_so_huu_han_lease_va_dem_lan_chay()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        var before = w.Version;

        w.MarkRunning("worker-A", T0.AddSeconds(60));

        Assert.Equal(WorkRequestStatus.Running, w.Status);
        Assert.Equal("worker-A", w.LeaseOwner);
        Assert.Equal(T0.AddSeconds(60), w.LeaseExpiresUtc);
        Assert.Equal(1, w.Attempts);
        Assert.NotEqual(before, w.Version); // token đồng thời đổi theo mỗi chuyển trạng thái
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("fail")]
    [InlineData("cancel")]
    public void Trang_thai_cuoi_xoa_lease(string how)
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.MarkRunning("A", T0);
        if (how == "complete")
            w.MarkCompleted("ok");
        if (how == "fail")
            w.MarkFailed("x");
        if (how == "cancel")
            w.MarkCancelled();

        Assert.Null(w.LeaseOwner);
        Assert.Null(w.LeaseExpiresUtc);
    }

    [Fact]
    public void Lease_con_han_hoac_khong_co_lease_khong_bi_thu_hoi()
    {
        var withLease = new WorkRequest(Guid.NewGuid(), "t", "d");
        withLease.MarkRunning("A", T0.AddSeconds(30));
        Assert.Equal(LeaseExpiryOutcome.NotExpired, withLease.ExpireLease(T0, 3));
        Assert.Equal(WorkRequestStatus.Running, withLease.Status);

        var legacy = new WorkRequest(Guid.NewGuid(), "t", "d");
        legacy.MarkRunning(); // dữ liệu cũ/trước khi có lease
        Assert.Equal(LeaseExpiryOutcome.NotExpired, legacy.ExpireLease(T0.AddDays(30), 3));
    }

    [Fact]
    public void Lease_het_han_dua_ve_Queued_roi_Failed_khi_qua_so_lan()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.MarkRunning("A", T0);
        Assert.Equal(LeaseExpiryOutcome.Requeued, w.ExpireLease(T0.AddSeconds(1), 2));
        Assert.Equal(WorkRequestStatus.Queued, w.Status);
        Assert.Null(w.LeaseOwner);

        w.MarkRunning("B", T0.AddSeconds(60));
        Assert.Equal(2, w.Attempts);
        Assert.Equal(LeaseExpiryOutcome.Failed, w.ExpireLease(T0.AddSeconds(61), 2));
        Assert.Equal(WorkRequestStatus.Failed, w.Status);
        Assert.Contains("2 lần", w.Summary);
    }

    [Fact]
    public void Cancelling_mo_coi_duoc_chot_Cancelled()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.MarkRunning("A", T0);
        w.RequestCancel();

        Assert.Equal(LeaseExpiryOutcome.Cancelled, w.ExpireLease(T0.AddSeconds(1), 3));
        Assert.Equal(WorkRequestStatus.Cancelled, w.Status);
    }

    [Fact]
    public void Nha_lease_khi_tat_em_khong_tinh_la_mot_lan_chay_va_Requeue_thu_cong_dem_lai_tu_dau()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.MarkRunning("A", T0);
        w.ReleaseLease();
        Assert.Equal(
            (WorkRequestStatus.Queued, 0, (string?)null),
            (w.Status, w.Attempts, w.LeaseOwner)
        );

        w.MarkRunning("A", T0);
        w.MarkFailed("x");
        w.Requeue();
        Assert.Equal(0, w.Attempts);
    }
}

public class LeaseTests
{
    private static AppDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options);

    private sealed class Rig : IAsyncDisposable
    {
        public string DbName { get; } = Guid.NewGuid().ToString();
        public TimeProvider Time { get; }
        public ManualTimeProvider Manual => (ManualTimeProvider)Time;
        public ServiceProvider Services { get; }
        public WorkLeaseStore Store { get; }

        public Rig(TimeProvider? time = null)
        {
            Time = time ?? new ManualTimeProvider();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(DbName));
            services.AddScoped<IEventOutbox>(sp => new EfEventOutbox(
                sp.GetRequiredService<AppDbContext>(),
                Time
            ));
            Services = services.BuildServiceProvider();
            Store = new WorkLeaseStore(Services.GetRequiredService<IServiceScopeFactory>(), Time);
        }

        /// <summary>Một "tiến trình Worker": DbContext, registry và OwnerId riêng, dùng chung DB và kho lease.</summary>
        public RunWorkRequestHandler Worker(
            string owner,
            double leaseSeconds = 60,
            double renewSeconds = 0,
            WorkMessageProcessorTests.FlakyState? state = null
        )
        {
            IWorkRepository repo = new WorkRepository(NewDb(DbName));
            if (state is not null)
                repo = new WorkMessageProcessorTests.FlakyRepository(repo, state);
            return new RunWorkRequestHandler(
                repo,
                new RunCancellationRegistry(),
                Store,
                new LeaseOptions
                {
                    OwnerId = owner,
                    LeaseSeconds = leaseSeconds,
                    RenewSeconds = renewSeconds,
                },
                Time
            );
        }

        public async Task<Guid> SeedAsync()
        {
            await using var db = NewDb(DbName);
            var w = new WorkRequest(Guid.NewGuid(), "t", "d");
            db.WorkRequests.Add(w);
            await db.SaveChangesAsync();
            return w.Id;
        }

        public async Task<WorkRequest> LoadAsync(Guid id)
        {
            await using var db = NewDb(DbName);
            return await db.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == id);
        }

        public async Task<List<OutboxMessage>> OutboxAsync()
        {
            await using var db = NewDb(DbName);
            return await db.Set<OutboxMessage>().AsNoTracking().ToListAsync();
        }

        public async Task ClaimAsDeadWorkerAsync(Guid id, string owner, bool withRun = false)
        {
            await using var db = NewDb(DbName);
            var w = await db.WorkRequests.SingleAsync(x => x.Id == id);
            w.MarkRunning(owner, Time.GetUtcNow().UtcDateTime + TimeSpan.FromSeconds(60));
            if (withRun)
                db.AgentRuns.Add(AgentRun.Start(id, "claude", "m", "T2"));
            await db.SaveChangesAsync();
        }

        public ValueTask DisposeAsync() => Services.DisposeAsync();
    }

    [Fact]
    public async Task Hai_worker_cung_doc_Queued_chi_mot_nguoi_nhan_viec_va_chay()
    {
        await using var rig = new Rig();
        var id = await rig.SeedAsync();
        using var barrier = new Barrier(2);

        WorkMessageProcessorTests.FlakyState Racing()
        {
            var fired = 0;
            return new WorkMessageProcessorTests.FlakyState
            {
                // Cả hai cùng đọc thấy Queued rồi mới được đi tiếp.
                AfterGet = () =>
                {
                    if (Interlocked.Exchange(ref fired, 1) == 0)
                        barrier.SignalAndWait(TimeSpan.FromSeconds(10));
                    return Task.CompletedTask;
                },
            };
        }

        var executions = 0;
        Func<WorkRequest, CancellationToken, Task<string>> run = async (_, _) =>
        {
            Interlocked.Increment(ref executions);
            await Task.Delay(50);
            return "done";
        };

        var a = Task.Run(() => rig.Worker("A", state: Racing()).HandleAsync(id, run, default));
        var b = Task.Run(() => rig.Worker("B", state: Racing()).HandleAsync(id, run, default));
        await Task.WhenAll(a, b);

        Assert.Equal(1, executions);
        var final = await rig.LoadAsync(id);
        Assert.Equal(WorkRequestStatus.Completed, final.Status);
        Assert.Equal(1, final.Attempts);
    }

    [Fact]
    public async Task Worker_chet_giua_chung_lease_het_han_request_duoc_worker_khac_nhan_lai()
    {
        await using var rig = new Rig();
        var id = await rig.SeedAsync();
        await rig.ClaimAsDeadWorkerAsync(id, "worker-A", withRun: true); // kill -9 ngay sau khi nhận việc

        Assert.Empty(await rig.Store.ReclaimExpiredAsync(3, 50, default)); // lease còn hạn: chưa ai được đụng

        rig.Manual.Advance(TimeSpan.FromSeconds(61));
        var reclaimed = Assert.Single(await rig.Store.ReclaimExpiredAsync(3, 50, default));
        Assert.Equal(LeaseExpiryOutcome.Requeued, reclaimed.Outcome);

        var requeued = await rig.LoadAsync(id);
        Assert.Equal(WorkRequestStatus.Queued, requeued.Status);
        Assert.Null(requeued.LeaseOwner);
        var evt = Assert.Single(await rig.OutboxAsync());
        Assert.Equal("workrequest.created", evt.RoutingKey);
        Assert.Equal("lease-reaper", evt.CorrelationId);
        await using (var db = NewDb(rig.DbName))
        {
            var run = await db.AgentRuns.AsNoTracking().SingleAsync();
            Assert.Equal(AgentRunStatus.Failed, run.Status);
            Assert.Contains("mất lease", run.ErrorMessage);
        }

        var status = await rig.Worker("worker-B")
            .HandleAsync(id, (_, _) => Task.FromResult("done"), default);

        Assert.Equal(WorkRequestStatus.Completed, status);
        Assert.Equal(2, (await rig.LoadAsync(id)).Attempts);
    }

    [Fact]
    public async Task Mat_lease_lien_tuc_den_so_lan_toi_da_thi_Failed()
    {
        await using var rig = new Rig();
        var id = await rig.SeedAsync();
        var outcomes = new List<LeaseExpiryOutcome>();

        for (var i = 0; i < 3; i++)
        {
            await rig.ClaimAsDeadWorkerAsync(id, $"worker-{i}");
            rig.Manual.Advance(TimeSpan.FromSeconds(61));
            outcomes.Add(
                Assert.Single(await rig.Store.ReclaimExpiredAsync(3, 50, default)).Outcome
            );
        }

        Assert.Equal(
            new[]
            {
                LeaseExpiryOutcome.Requeued,
                LeaseExpiryOutcome.Requeued,
                LeaseExpiryOutcome.Failed,
            },
            outcomes
        );
        var w = await rig.LoadAsync(id);
        Assert.Equal(WorkRequestStatus.Failed, w.Status);
        Assert.Contains("3 lần", w.Summary);
        Assert.Equal(2, (await rig.OutboxAsync()).Count); // chỉ hai lần đưa về Queued mới phát sự kiện
    }

    [Fact]
    public async Task Heartbeat_giu_lease_song_trong_luc_run_dai_hon_lease()
    {
        await using var rig = new Rig(TimeProvider.System);
        var id = await rig.SeedAsync();
        var worker = rig.Worker("A", leaseSeconds: 1.0, renewSeconds: 0.2);

        var running = worker.HandleAsync(
            id,
            async (_, t) =>
            {
                await Task.Delay(2800, t);
                return "ok";
            },
            default
        );

        await Task.Delay(1800); // gấp hơn hai lần thời hạn lease gốc
        Assert.Empty(await rig.Store.ReclaimExpiredAsync(3, 50, default));
        Assert.Equal(WorkRequestStatus.Running, (await rig.LoadAsync(id)).Status);
        Assert.Equal(WorkRequestStatus.Completed, await running);
    }

    [Fact]
    public async Task Mat_lease_giua_chung_thi_run_cu_bi_huy_va_khong_ghi_de_trang_thai()
    {
        await using var rig = new Rig(TimeProvider.System);
        var id = await rig.SeedAsync();
        var worker = rig.Worker("A", leaseSeconds: 0.4, renewSeconds: 0.1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawCancel = false;

        var running = worker.HandleAsync(
            id,
            async (_, t) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, t);
                }
                catch (OperationCanceledException)
                {
                    sawCancel = true;
                    throw;
                }
                return "never";
            },
            default
        );
        await started.Task;

        // Giả lập reaper của Worker khác thu hồi. Heartbeat có thể vừa gia hạn nên thử lại cho tới khi thu hồi được.
        IReadOnlyList<LeaseReclaim> reclaimed = Array.Empty<LeaseReclaim>();
        for (var i = 0; i < 40 && reclaimed.Count == 0; i++)
        {
            await using (var db = NewDb(rig.DbName))
            {
                var row = await db.WorkRequests.SingleAsync(x => x.Id == id);
                var p = db.Entry(row).Property(x => x.LeaseExpiresUtc);
                p.CurrentValue = DateTime.UtcNow.AddMinutes(-1);
                p.IsModified = true;
                await db.SaveChangesAsync();
            }
            reclaimed = await rig.Store.ReclaimExpiredAsync(3, 50, default);
        }

        Assert.Equal(LeaseExpiryOutcome.Requeued, Assert.Single(reclaimed).Outcome);
        var finalStatus = await running.WaitAsync(TimeSpan.FromSeconds(10)); // heartbeat nhận ra mất lease → huỷ run
        Assert.True(sawCancel);
        Assert.Equal(WorkRequestStatus.Queued, finalStatus);
        Assert.Equal(WorkRequestStatus.Queued, (await rig.LoadAsync(id)).Status); // không bị ghi đè thành Failed/Cancelled
    }

    [Fact]
    public async Task Tat_em_giua_luc_chay_tra_request_ve_Queued_va_worker_khac_nhan_ngay()
    {
        await using var rig = new Rig();
        var id = await rig.SeedAsync();
        using var shutdown = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var running = rig.Worker("A")
            .HandleAsync(
                id,
                async (_, t) =>
                {
                    started.SetResult();
                    await Task.Delay(Timeout.Infinite, t);
                    return "never";
                },
                shutdown.Token
            );
        await started.Task;

        shutdown.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        var released = await rig.LoadAsync(id);
        Assert.Equal(WorkRequestStatus.Queued, released.Status);
        Assert.Null(released.LeaseOwner);
        Assert.Equal(0, released.Attempts);
        Assert.Equal(
            WorkRequestStatus.Completed,
            await rig.Worker("B").HandleAsync(id, (_, _) => Task.FromResult("ok"), default)
        );
    }

    [Fact]
    public async Task API_huy_dung_luc_run_ket_thuc_thi_trang_thai_cuoi_la_Cancelled()
    {
        await using var rig = new Rig();
        var id = await rig.SeedAsync();
        var gate = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var running = rig.Worker("A")
            .HandleAsync(
                id,
                async (_, _) =>
                {
                    started.SetResult();
                    return await gate.Task;
                },
                default
            );
        await started.Task;

        await using (var apiDb = NewDb(rig.DbName))
        {
            var cancel = new CancelWorkRequestHandler(
                new WorkRepository(apiDb),
                new EfEventOutbox(apiDb, rig.Time)
            );
            Assert.Equal(LifecycleOutcome.Ok, (await cancel.HandleAsync(id, "c", default)).Outcome);
        }

        gate.SetResult("ok"); // run xong như thể không biết đã bị huỷ
        Assert.Equal(WorkRequestStatus.Cancelled, await running);
    }

    [Fact]
    public async Task Su_kien_huy_khong_chot_Cancelled_khi_worker_khac_con_giu_lease()
    {
        await using var rig = new Rig();
        var id = await rig.SeedAsync();
        await rig.ClaimAsDeadWorkerAsync(id, "worker-A");
        await using (var db = NewDb(rig.DbName))
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == id);
            w.RequestCancel();
            await db.SaveChangesAsync();
        }

        var handler = new HandleCancelRequestedHandler(
            new RunCancellationRegistry(),
            new WorkRepository(NewDb(rig.DbName)),
            rig.Time
        );

        await handler.HandleAsync(id, default);
        Assert.Equal(WorkRequestStatus.Cancelling, (await rig.LoadAsync(id)).Status); // worker-A tự chốt

        rig.Manual.Advance(TimeSpan.FromSeconds(61)); // worker-A đã chết
        await new HandleCancelRequestedHandler(
            new RunCancellationRegistry(),
            new WorkRepository(NewDb(rig.DbName)),
            rig.Time
        ).HandleAsync(id, default);
        Assert.Equal(WorkRequestStatus.Cancelled, (await rig.LoadAsync(id)).Status);
    }

    [Fact]
    public async Task Reaper_chot_Cancelled_cho_request_dang_huy_ma_worker_giu_da_chet()
    {
        await using var rig = new Rig();
        var id = await rig.SeedAsync();
        await rig.ClaimAsDeadWorkerAsync(id, "worker-A");
        await using (var db = NewDb(rig.DbName))
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == id);
            w.RequestCancel();
            await db.SaveChangesAsync();
        }

        rig.Manual.Advance(TimeSpan.FromSeconds(61));
        var reclaimed = Assert.Single(await rig.Store.ReclaimExpiredAsync(3, 50, default));

        Assert.Equal(LeaseExpiryOutcome.Cancelled, reclaimed.Outcome);
        Assert.Equal(WorkRequestStatus.Cancelled, (await rig.LoadAsync(id)).Status);
        Assert.Empty(await rig.OutboxAsync()); // huỷ rồi thì không phát sự kiện chạy lại
    }

    [Fact]
    public async Task Renew_chi_thanh_cong_voi_dung_chu_so_huu_va_khong_doi_Version()
    {
        await using var rig = new Rig();
        var id = await rig.SeedAsync();
        await rig.ClaimAsDeadWorkerAsync(id, "worker-A");
        var before = await rig.LoadAsync(id);

        rig.Manual.Advance(TimeSpan.FromSeconds(30));
        Assert.False(await rig.Store.RenewAsync(id, "worker-B", TimeSpan.FromSeconds(60), default));
        Assert.True(await rig.Store.RenewAsync(id, "worker-A", TimeSpan.FromSeconds(60), default));

        var after = await rig.LoadAsync(id);
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(
            rig.Manual.GetUtcNow().UtcDateTime + TimeSpan.FromSeconds(60),
            after.LeaseExpiresUtc
        );
    }
}
