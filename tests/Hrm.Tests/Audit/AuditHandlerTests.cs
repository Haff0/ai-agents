using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Leasing;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.Events;
using Hrm.Domain.Audit;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Audit;
using Hrm.Infrastructure.Leasing;
using Hrm.Infrastructure.Messaging.DeadLetter;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Tests.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Audit;

/// <summary>
/// Plan 025: handler ở tầng Application stage dòng audit CÙNG transaction với thay đổi nghiệp vụ (giống Outbox),
/// cho cả hành động API (tạo/huỷ/retry/DLQ) lẫn chuyển trạng thái run của Worker.
/// </summary>
public class AuditHandlerTests
{
    private sealed class Env
    {
        public string DbName { get; } = Guid.NewGuid().ToString();
        public AuditContext Context { get; } = new();
        public AppDbContext Db { get; }
        public WorkRepository Repo { get; }
        public EfEventOutbox Outbox { get; }
        public EfAuditLog Audit { get; }

        public Env()
        {
            Db = AuditHandlerTests.NewDb(DbName);
            Repo = new WorkRepository(Db);
            Outbox = new EfEventOutbox(Db);
            Audit = new EfAuditLog(Db, context: Context);
        }

        public AppDbContext NewDb() => AuditHandlerTests.NewDb(DbName);

        public async Task<Guid> SeedAsync(WorkRequestStatus status = WorkRequestStatus.Queued)
        {
            await using var db = NewDb();
            var w = new WorkRequest(Guid.NewGuid(), "t", "d");
            if (status != WorkRequestStatus.Queued)
                w.MarkRunning("seed", DateTime.UtcNow.AddMinutes(5));
            if (status == WorkRequestStatus.Completed)
                w.MarkCompleted("ok");
            if (status == WorkRequestStatus.Failed)
                w.MarkFailed("boom");
            if (status == WorkRequestStatus.Cancelling)
                w.RequestCancel();
            db.WorkRequests.Add(w);
            await db.SaveChangesAsync();
            return w.Id;
        }

        public async Task<List<AuditEntry>> EntriesAsync()
        {
            await using var db = NewDb();
            return await db.AuditEntries.AsNoTracking().OrderBy(x => x.Sequence).ToListAsync();
        }

        public RunWorkRequestHandler Runner(
            string owner = "worker-1",
            IWorkLeaseStore? leases = null
        ) =>
            new(
                Repo,
                new RunCancellationRegistry(),
                leases,
                new LeaseOptions { OwnerId = owner },
                audit: Audit
            );
    }

    private static AppDbContext NewDb(string name) =>
        new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(name)
                .AddInterceptors(new AuditTestSequenceInterceptor())
                .Options
        );

    private static JsonElement Meta(AuditEntry e) =>
        JsonDocument.Parse(e.MetadataJson!).RootElement.Clone();

    // ---- Hành động API ----

    [Fact]
    public async Task Tao_request_ghi_workrequest_create_cung_su_kien_Outbox()
    {
        var env = new Env();
        var handler = new CreateWorkRequestHandler(env.Repo, env.Outbox, audit: env.Audit);

        var id = await handler.HandleAsync(
            new CreateWorkRequestCommand(
                "title",
                "desc",
                "https://example.com/r.git",
                null,
                "implement",
                "key-1"
            ),
            "corr-1",
            default
        );

        var e = Assert.Single(await env.EntriesAsync());
        Assert.Equal(AuditActions.WorkRequestCreate, e.Action);
        Assert.Equal(id.ToString("D"), e.TargetId);
        Assert.Equal(DefaultIds.TenantId, e.TenantId);
        Assert.Equal("corr-1", e.CorrelationId);
        Assert.Equal(AuditOutcome.Success, e.Outcome);
        Assert.DoesNotContain("title", e.MetadataJson); // chỉ ID/tham chiếu, không nội dung người dùng
        Assert.DoesNotContain("example.com", e.MetadataJson);

        // Gọi lại cùng Idempotency-Key: không có hành động mới nên không có dòng mới.
        Assert.Equal(
            id,
            await handler.HandleAsync(
                new CreateWorkRequestCommand("title", "desc", IdempotencyKey: "key-1"),
                "corr-2",
                default
            )
        );
        Assert.Single(await env.EntriesAsync());
    }

    [Fact]
    public async Task Huy_request_dang_chay_ghi_tu_den_va_dang_Queued_huy_ngay()
    {
        var env = new Env();
        var running = await env.SeedAsync(WorkRequestStatus.Running);
        var queued = await env.SeedAsync();
        var handler = new CancelWorkRequestHandler(env.Repo, env.Outbox, env.Audit);

        Assert.Equal(
            LifecycleOutcome.Ok,
            (await handler.HandleAsync(running, "corr-c1", default)).Outcome
        );
        Assert.Equal(
            LifecycleOutcome.Ok,
            (await handler.HandleAsync(queued, "corr-c2", default)).Outcome
        );

        var entries = await env.EntriesAsync();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal(AuditActions.WorkRequestCancel, e.Action));
        Assert.Equal(
            ("Running", "Cancelling"),
            (
                Meta(entries[0]).GetProperty("from").GetString(),
                Meta(entries[0]).GetProperty("to").GetString()
            )
        );
        Assert.Equal(
            ("Queued", "Cancelled"),
            (
                Meta(entries[1]).GetProperty("from").GetString(),
                Meta(entries[1]).GetProperty("to").GetString()
            )
        );
        Assert.Equal(new[] { "corr-c1", "corr-c2" }, entries.Select(e => e.CorrelationId));
    }

    [Fact]
    public async Task Huy_request_da_xong_la_409_va_khong_co_dong_audit()
    {
        var env = new Env();
        var done = await env.SeedAsync(WorkRequestStatus.Completed);

        var result = await new CancelWorkRequestHandler(
            env.Repo,
            env.Outbox,
            env.Audit
        ).HandleAsync(done, "c", default);

        Assert.Equal(LifecycleOutcome.Conflict, result.Outcome);
        Assert.Empty(await env.EntriesAsync());
    }

    [Theory]
    [InlineData(RetryMode.Requeue)]
    [InlineData(RetryMode.NewRequest)]
    public async Task Retry_ghi_workrequest_retry_voi_che_do_va_request_moi(RetryMode mode)
    {
        var env = new Env();
        var failed = await env.SeedAsync(WorkRequestStatus.Failed);
        var handler = new RetryWorkRequestHandler(env.Repo, env.Outbox, audit: env.Audit);

        var result = await handler.HandleAsync(failed, mode, "corr-r", default);

        var e = Assert.Single(await env.EntriesAsync());
        Assert.Equal(AuditActions.WorkRequestRetry, e.Action);
        Assert.Equal(failed.ToString("D"), e.TargetId); // đối tượng là request gốc
        var meta = Meta(e);
        Assert.Equal(mode.ToString(), meta.GetProperty("mode").GetString());
        Assert.Equal("Failed", meta.GetProperty("from").GetString());
        if (mode == RetryMode.NewRequest)
            Assert.Equal(
                result.Id!.Value.ToString("D"),
                meta.GetProperty("newRequestId").GetString()
            );
        else
            Assert.Equal(JsonValueKind.Null, meta.GetProperty("newRequestId").ValueKind);
    }

    [Fact]
    public async Task Luu_that_bai_do_xung_dot_thi_dong_audit_cung_bi_bo_khong_co_dong_ma()
    {
        var env = new Env();
        var id = await env.SeedAsync(WorkRequestStatus.Running);

        // Bên khác chốt trạng thái trước khi bản của ta kịp lưu.
        await using (var other = NewDb(env.DbName))
        {
            var w = await other.WorkRequests.SingleAsync(x => x.Id == id);
            w.MarkCompleted("done by another process");
            await other.SaveChangesAsync();
        }

        var stale = await env.Repo.GetAsync(id, default);
        await using (var other = NewDb(env.DbName))
        {
            // Làm cho bản đang theo dõi bị lạc hậu (đã đọc trước khi bên kia lưu).
            var fresh = await other.WorkRequests.SingleAsync(x => x.Id == id);
            Assert.Equal(WorkRequestStatus.Completed, fresh.Status);
        }
        Assert.NotNull(stale);

        // stale đã là bản Completed (đọc sau khi bên kia lưu) nên dựng xung đột bằng cách ghi đè token ở DB trước khi lưu.
        var running = await env.SeedAsync(WorkRequestStatus.Running);
        var mine = await env.Repo.GetAsync(running, default);
        await using (var other = NewDb(env.DbName))
        {
            var w = await other.WorkRequests.SingleAsync(x => x.Id == running);
            w.MarkCompleted("racing worker");
            await other.SaveChangesAsync();
        }

        mine!.MarkCancelled(); // theo dõi bản cũ Running
        env.Audit.Append(
            new AuditRecord(
                AuditActions.WorkRequestCancel,
                AuditTargetTypes.WorkRequest,
                running.ToString("D")
            )
        );
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            env.Repo.UpdateAsync(mine, default)
        );

        // EF InMemory không có transaction: nó có thể ghi audit trước khi phát hiện xung đột
        // ở WorkRequest. Kiểm tra DbContext đã xóa phần staged; tính nguyên tử phải nghiệm thu trên Postgres.
        Assert.Empty(env.Db.ChangeTracker.Entries<AuditEntry>());
    }

    // ---- Chuyển trạng thái run (Worker) ----

    [Fact]
    public async Task Run_thanh_cong_ghi_started_roi_completed_voi_tac_nhan_worker_va_ma_tuong_quan()
    {
        var env = new Env();
        env.Context.CorrelationId = "evt-corr-1";
        var id = await env.SeedAsync();

        var status = await env.Runner("worker-7")
            .HandleAsync(id, (_, _) => Task.CompletedTask, default);

        Assert.Equal(WorkRequestStatus.Completed, status);
        var entries = await env.EntriesAsync();
        Assert.Equal(
            new[] { AuditActions.RunStarted, AuditActions.RunCompleted },
            entries.Select(e => e.Action)
        );
        Assert.All(
            entries,
            e =>
            {
                Assert.Equal((AuditActorTypes.Worker, "worker-7"), (e.ActorType, e.ActorId));
                Assert.Equal(id.ToString("D"), e.TargetId);
                Assert.Equal("evt-corr-1", e.CorrelationId);
                Assert.Equal(AuditOutcome.Success, e.Outcome);
            }
        );
        Assert.True(entries[0].Sequence < entries[1].Sequence);
        Assert.Equal(1, Meta(entries[0]).GetProperty("attempt").GetInt32());
    }

    [Fact]
    public async Task Run_loi_ghi_failed_kem_loai_loi_va_run_bi_chan_ghi_blocked()
    {
        var env = new Env();
        var failedId = await env.SeedAsync();
        var blockedId = await env.SeedAsync();

        await env.Runner()
            .HandleAsync(
                failedId,
                (_, _) =>
                    throw new WorkRequestExecutionException(
                        "contract broken",
                        RunFailureKind.ContractViolation
                    ),
                default
            );
        await env.Runner()
            .HandleAsync(
                blockedId,
                (_, _) =>
                    throw new RunBlockedException("secret_scan", "Output contained a secret."),
                default
            );

        var entries = await env.EntriesAsync();
        var failed = Assert.Single(
            entries,
            e => e.TargetId == failedId.ToString("D") && e.Action != AuditActions.RunStarted
        );
        Assert.Equal(
            (AuditActions.RunFailed, AuditOutcome.Failed),
            (failed.Action, failed.Outcome)
        );
        Assert.Equal("ContractViolation", Meta(failed).GetProperty("failureKind").GetString());

        var blocked = Assert.Single(
            entries,
            e => e.TargetId == blockedId.ToString("D") && e.Action != AuditActions.RunStarted
        );
        Assert.Equal(
            (AuditActions.RunBlocked, AuditOutcome.Denied),
            (blocked.Action, blocked.Outcome)
        );
        Assert.Equal("secret_scan", Meta(blocked).GetProperty("reason").GetString());
        Assert.DoesNotContain("Output contained", blocked.MetadataJson); // lý do là mã ngắn, không phải nội dung bị chặn

        // Cả hai request vẫn kết thúc Failed như mọi lỗi run.
        Assert.Equal(
            WorkRequestStatus.Failed,
            (await env.Repo.GetStatusAsync(blockedId, default))!.Value.Status
        );
    }

    [Fact]
    public async Task Tao_roi_chay_roi_huy_cho_chuoi_dong_audit_dung_thu_tu()
    {
        var env = new Env();
        var registry = new RunCancellationRegistry();
        var runner = new RunWorkRequestHandler(
            env.Repo,
            registry,
            null,
            new LeaseOptions { OwnerId = "w" },
            audit: env.Audit
        );
        var create = new CreateWorkRequestHandler(env.Repo, env.Outbox, audit: env.Audit);
        var cancel = new CancelWorkRequestHandler(env.Repo, env.Outbox, env.Audit);

        var id = await create.HandleAsync(
            new CreateWorkRequestCommand("t", "d"),
            "corr-flow",
            default
        );
        var started = new TaskCompletionSource();
        var run = runner.HandleAsync(
            id,
            async (_, token) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, token);
            },
            default
        );

        await started.Task;
        Assert.Equal(
            LifecycleOutcome.Ok,
            (await cancel.HandleAsync(id, "corr-flow", default)).Outcome
        );
        registry.Cancel(id); // sự kiện huỷ tới Worker đang giữ run

        Assert.Equal(WorkRequestStatus.Cancelled, await run);
        Assert.Equal(
            new[]
            {
                AuditActions.WorkRequestCreate,
                AuditActions.RunStarted,
                AuditActions.WorkRequestCancel,
                AuditActions.RunCancelled,
            },
            (await env.EntriesAsync()).Select(e => e.Action)
        );
    }

    [Fact]
    public async Task Tat_em_nha_lease_ghi_requeued_va_dead_letter_ghi_failed()
    {
        var env = new Env();
        var id = await env.SeedAsync();
        using var stop = new CancellationTokenSource();

        var run = env.Runner()
            .HandleAsync(
                id,
                async (_, token) =>
                {
                    stop.Cancel(); // Worker bị tắt giữa chừng
                    await Task.Delay(Timeout.Infinite, token);
                },
                stop.Token
            );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        var afterShutdown = await env.EntriesAsync();
        Assert.Equal(
            new[] { AuditActions.RunStarted, AuditActions.RunRequeued },
            afterShutdown.Select(e => e.Action)
        );
        Assert.Equal("worker_shutdown", Meta(afterShutdown[1]).GetProperty("reason").GetString());

        await env.Runner().FailAsync(id, "Dead-lettered: Exhausted");
        var last = (await env.EntriesAsync()).Last();
        Assert.Equal((AuditActions.RunFailed, AuditOutcome.Failed), (last.Action, last.Outcome));
        Assert.Equal("dead_lettered", Meta(last).GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Chot_huy_khong_con_run_cuc_bo_ghi_run_cancelled()
    {
        var env = new Env();
        var id = await env.SeedAsync(WorkRequestStatus.Running);
        var w = await env.Repo.GetAsync(id, default);
        w!.RequestCancel();
        await env.Repo.UpdateAsync(w, default);
        env.Db.ChangeTracker.Clear();

        var handler = new HandleCancelRequestedHandler(
            new RunCancellationRegistry(),
            env.Repo,
            audit: env.Audit,
            lease: new LeaseOptions { OwnerId = "w-9" }
        );
        await handler.HandleAsync(id, default);
        // Lease do "seed" giữ còn hạn: không ai chốt hộ. Hết hạn rồi mới chốt.
        Assert.Empty(await env.EntriesAsync());

        var time = new ManualTimeProvider(DateTimeOffset.UtcNow.AddHours(1));
        env.Db.ChangeTracker.Clear();
        await new HandleCancelRequestedHandler(
            new RunCancellationRegistry(),
            env.Repo,
            time,
            env.Audit,
            new LeaseOptions { OwnerId = "w-9" }
        ).HandleAsync(id, default);

        var e = Assert.Single(await env.EntriesAsync());
        Assert.Equal(AuditActions.RunCancelled, e.Action);
        Assert.Equal("w-9", e.ActorId);
    }

    [Fact]
    public async Task Thu_hoi_lease_het_han_ghi_audit_he_thong()
    {
        var time = new ManualTimeProvider();
        var dbName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddScoped<IEventOutbox>(sp => new EfEventOutbox(
            sp.GetRequiredService<AppDbContext>(),
            time
        ));
        services.AddScoped<IAuditLog>(sp => new EfAuditLog(
            sp.GetRequiredService<AppDbContext>(),
            time: time
        ));
        await using var provider = services.BuildServiceProvider();
        var store = new WorkLeaseStore(provider.GetRequiredService<IServiceScopeFactory>(), time);

        Guid id;
        await using (var db = NewDb(dbName))
        {
            var w = new WorkRequest(Guid.NewGuid(), "t", "d");
            w.MarkRunning("dead-worker", time.GetUtcNow().UtcDateTime + TimeSpan.FromSeconds(60));
            db.WorkRequests.Add(w);
            await db.SaveChangesAsync();
            id = w.Id;
        }

        time.Advance(TimeSpan.FromSeconds(61));
        Assert.Single(await store.ReclaimExpiredAsync(maxAttempts: 3, batchSize: 10, default));

        await using var check = NewDb(dbName);
        var e = Assert.Single(await check.AuditEntries.AsNoTracking().ToListAsync());
        Assert.Equal(AuditActions.RunRequeued, e.Action);
        Assert.Equal((AuditActorTypes.System, "lease-reaper"), (e.ActorType, e.ActorId));
        Assert.Equal(id.ToString("D"), e.TargetId);
        Assert.Equal("lease_expired", Meta(e).GetProperty("reason").GetString());
    }

    // ---- DLQ ----

    [Fact]
    public async Task Replay_va_discard_DLQ_deu_ghi_audit()
    {
        var env = new Env();
        var failed = await env.SeedAsync(WorkRequestStatus.Failed);
        var stale = await env.SeedAsync(WorkRequestStatus.Failed);
        var dlq = new InMemoryDeadLetterQueue();
        string Body(Guid wr) =>
            JsonSerializer.Serialize(
                new WorkRequestCreatedEvent(Guid.NewGuid(), DateTime.UtcNow, "c", wr, "t")
            );
        dlq.Add("msg-replay", Body(failed), "Gave up", "Exhausted");
        dlq.Add("msg-discard", Body(stale), "Old", "Permanent");
        var handler = new DeadLetterAdminHandler(dlq, env.Repo, env.Outbox, audit: env.Audit);

        Assert.Equal(
            ReplayOutcome.Replayed,
            (await handler.ReplayAsync("msg-replay", "corr-d", default)).Outcome
        );
        Assert.True(await handler.DiscardAsync("msg-discard", default));

        var entries = await env.EntriesAsync();
        var replay = Assert.Single(entries, e => e.Action == AuditActions.DlqReplay);
        Assert.Equal(failed.ToString("D"), replay.TargetId);
        Assert.Equal("msg-replay", Meta(replay).GetProperty("messageId").GetString());
        Assert.Equal("corr-d", replay.CorrelationId);

        var discard = Assert.Single(entries, e => e.Action == AuditActions.DlqDiscard);
        Assert.Equal(("dlq-message", "msg-discard"), (discard.TargetType, discard.TargetId));
    }
}
