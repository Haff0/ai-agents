using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging;
using Hrm.Infrastructure.Messaging.DeadLetter;
using Hrm.Infrastructure.Messaging.Inbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Tests.Messaging;
using Hrm.Worker;
using Hrm.Worker.Consumers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;

namespace Hrm.Tests.Integration;

/// <summary>
/// Chạy consumer THẬT của Worker trên RabbitMQ thật (cần HRM_TEST_RABBIT_HOST) với DB InMemory và pipeline giả:
/// kiểm chứng ack thủ công, khử trùng lặp, retry theo TTL queue, DLQ và công cụ xem/phát lại DLQ.
/// Không chạy được ở máy không có broker nên tự Skip; CI job "integration" chạy thật.
/// </summary>
public class RabbitConsumerIntegrationTests
{
    private const string Env = RabbitTestEnv.HostEnv;

    private sealed class Rig : IAsyncDisposable
    {
        public RabbitOptions Rabbit { get; }
        public WorkerOptions Worker { get; }
        public WorkMessageProcessorTests.CountingPipeline Pipeline { get; } = new();
        public WorkMessageProcessorTests.FlakyState Flaky { get; } = new();
        public ServiceProvider Services { get; }
        public RabbitEventConsumer Consumer { get; }
        public WorkerStatus Status { get; } = new();
        private readonly string _dbName = Guid.NewGuid().ToString();

        public Rig(string retryDelays, int maxConcurrent = 1, int graceSeconds = 5)
        {
            Rabbit = RabbitTestEnv.NewOptions(retryDelays);
            Worker = new WorkerOptions
            {
                MaxConcurrentRuns = maxConcurrent,
                ShutdownGraceSeconds = graceSeconds,
            };

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(_dbName));
            services.AddScoped<WorkRepository>();
            services.AddScoped<IWorkRepository>(sp => new WorkMessageProcessorTests.FlakyRepository(
                sp.GetRequiredService<WorkRepository>(),
                Flaky
            ));
            services.AddSingleton<RunCancellationRegistry>();
            services.AddScoped<RunWorkRequestHandler>();
            services.AddScoped<HandleCancelRequestedHandler>();
            services.AddScoped<IInbox, EfInbox>();
            services.AddSingleton<IWorkExecutionPipeline>(Pipeline);
            Services = services.BuildServiceProvider();

            var processor = new WorkMessageProcessor(
                Services.GetRequiredService<IServiceScopeFactory>(),
                Rabbit,
                NullLogger<WorkMessageProcessor>.Instance
            );
            Consumer = new RabbitEventConsumer(
                NullLogger<RabbitEventConsumer>.Instance,
                Rabbit,
                Worker,
                new RabbitConnectionFactory(),
                Services.GetRequiredService<IServiceScopeFactory>(),
                processor,
                Status
            );
        }

        public async Task StartAsync()
        {
            await Consumer.StartAsync(default);
            await WaitUntilAsync(
                () => Task.FromResult(Status.IsConsuming),
                TimeSpan.FromSeconds(15)
            );
        }

        public async Task<Guid> SeedAsync()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var w = new WorkRequest(Guid.NewGuid(), "t", "d");
            db.WorkRequests.Add(w);
            await db.SaveChangesAsync();
            return w.Id;
        }

        public async Task<WorkRequestStatus> StatusOfAsync(Guid id)
        {
            using var scope = Services.CreateScope();
            return (
                await scope
                    .ServiceProvider.GetRequiredService<AppDbContext>()
                    .WorkRequests.AsNoTracking()
                    .SingleAsync(x => x.Id == id)
            ).Status;
        }

        public async Task PublishCreatedAsync(Guid workRequestId, Guid? eventId = null)
        {
            await using var bus = RabbitMqEventBus.Create(Rabbit);
            await bus.PublishAsync(
                new WorkRequestCreatedEvent(
                    eventId ?? Guid.NewGuid(),
                    DateTime.UtcNow,
                    "corr",
                    workRequestId,
                    "t"
                ),
                default
            );
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Consumer.StopAsync(default);
            }
            catch
            { /* đã dừng */
            }
            Consumer.Dispose();
            await Services.DisposeAsync();
            await RabbitTestEnv.CleanupAsync(Rabbit);
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
                return;
            await Task.Delay(100);
        }
        throw new TimeoutException("Điều kiện không đạt trong thời hạn chờ.");
    }

    [IntegrationFact(Env)]
    public async Task Consumer_that_xu_ly_nhieu_request_va_bo_qua_message_gui_trung()
    {
        await using var rig = new Rig("1s", maxConcurrent: 3);
        await rig.StartAsync();

        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
            ids.Add(await rig.SeedAsync());
        foreach (var id in ids)
            await rig.PublishCreatedAsync(id);

        // Gửi trùng đúng EventId của một request đã có.
        var duplicateEvent = Guid.NewGuid();
        var dupId = await rig.SeedAsync();
        await rig.PublishCreatedAsync(dupId, duplicateEvent);
        await rig.PublishCreatedAsync(dupId, duplicateEvent);
        ids.Add(dupId);

        await WaitUntilAsync(
            async () =>
            {
                foreach (var id in ids)
                    if (await rig.StatusOfAsync(id) != WorkRequestStatus.Completed)
                        return false;
                return true;
            },
            TimeSpan.FromSeconds(30)
        );

        await Task.Delay(500); // chờ bản trùng (nếu có) được xử lý/bỏ qua
        Assert.Equal(ids.Count, rig.Pipeline.Count);
    }

    [IntegrationFact(Env)]
    public async Task Loi_ha_tang_tam_thoi_di_qua_retry_queue_roi_thanh_cong()
    {
        await using var rig = new Rig("1s,1s");
        await rig.StartAsync();
        var id = await rig.SeedAsync();
        rig.Flaky.FailNext(2); // hai lần đọc DB đầu thất bại

        await rig.PublishCreatedAsync(id);

        await WaitUntilAsync(
            async () => await rig.StatusOfAsync(id) == WorkRequestStatus.Completed,
            TimeSpan.FromSeconds(30)
        );
        Assert.Equal(1, rig.Pipeline.Count);
    }

    [IntegrationFact(Env)]
    public async Task Het_so_lan_thu_vao_DLQ_kem_ly_do_va_replay_chay_lai_duoc()
    {
        await using var rig = new Rig("1s"); // tổng 2 lần thử
        await rig.StartAsync();
        var id = await rig.SeedAsync();
        rig.Flaky.FailNext(2);

        await rig.PublishCreatedAsync(id);

        var dlq = new RabbitDeadLetterQueue(rig.Rabbit);
        IReadOnlyList<DeadLetterEntry> entries = Array.Empty<DeadLetterEntry>();
        await WaitUntilAsync(
            async () =>
            {
                entries = await dlq.ListAsync(10, default);
                return entries.Count == 1;
            },
            TimeSpan.FromSeconds(30)
        );

        var entry = entries[0];
        Assert.Equal(id, entry.WorkRequestId);
        Assert.Equal("Exhausted", entry.Kind);
        Assert.Contains("Gave up after 2 attempt(s)", entry.Reason);
        await WaitUntilAsync(
            async () => await rig.StatusOfAsync(id) == WorkRequestStatus.Failed,
            TimeSpan.FromSeconds(10)
        );

        // Phát lại: request Failed → Queued, sự kiện mới vào Outbox; gửi nó (giả lập dispatcher) thì chạy xong.
        using (var scope = rig.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = new DeadLetterAdminHandler(
                dlq,
                scope.ServiceProvider.GetRequiredService<IWorkRepository>(),
                new Hrm.Infrastructure.Messaging.Outbox.EfEventOutbox(db)
            );
            var result = await admin.ReplayAsync(entry.MessageId, "replay", default);
            Assert.Equal(ReplayOutcome.Replayed, result.Outcome);
        }

        await rig.PublishCreatedAsync(id);
        await WaitUntilAsync(
            async () => await rig.StatusOfAsync(id) == WorkRequestStatus.Completed,
            TimeSpan.FromSeconds(30)
        );
        Assert.Empty(await dlq.ListAsync(10, default));
    }

    [IntegrationFact(Env)]
    public async Task Tat_em_het_han_cho_thi_huy_run_nha_lease_va_message_quay_ve_hang_doi()
    {
        await using var rig = new Rig("1s", graceSeconds: 1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Pipeline.Behavior = async (_, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return "never";
        };
        await rig.StartAsync();
        var id = await rig.SeedAsync();
        await rig.PublishCreatedAsync(id);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15));

        await rig.Consumer.StopAsync(default); // SIGTERM: chờ 1s rồi huỷ run

        Assert.Equal(WorkRequestStatus.Queued, await rig.StatusOfAsync(id));
        await using var conn = await RabbitTestEnv.ConnectAsync(rig.Rabbit);
        await using var ch = await conn.CreateChannelAsync();
        // BasicNack/requeue được broker xử lý bất đồng bộ. StopAsync đã kết thúc
        // không đồng nghĩa passive declare từ connection khác thấy message ngay lập tức.
        await WaitUntilAsync(
            async () =>
            {
                var queue = await ch.QueueDeclarePassiveAsync(rig.Rabbit.Queue);
                return queue.MessageCount == 1u;
            },
            TimeSpan.FromSeconds(10)
        ); // trả về hàng đợi, không mất, không vào DLQ
        Assert.Equal(
            0u,
            (await ch.QueueDeclarePassiveAsync(rig.Rabbit.DeadLetterQueue)).MessageCount
        );
    }

    [IntegrationFact(Env)]
    public async Task Run_dang_chay_kip_xong_trong_han_cho_thi_ack_binh_thuong_khi_tat()
    {
        await using var rig = new Rig("1s", graceSeconds: 20);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Pipeline.Behavior = async (_, _) =>
        {
            started.TrySetResult();
            await Task.Delay(1500);
            return "done";
        };
        await rig.StartAsync();
        var id = await rig.SeedAsync();
        await rig.PublishCreatedAsync(id);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15));

        await rig.Consumer.StopAsync(default);

        Assert.Equal(WorkRequestStatus.Completed, await rig.StatusOfAsync(id));
        await using var conn = await RabbitTestEnv.ConnectAsync(rig.Rabbit);
        await using var ch = await conn.CreateChannelAsync();
        Assert.Equal(0u, (await ch.QueueDeclarePassiveAsync(rig.Rabbit.Queue)).MessageCount);
    }

    [IntegrationFact(Env)]
    public async Task Message_hong_vao_DLQ_ngay_voi_ly_do_khong_retry()
    {
        await using var rig = new Rig("1s");
        await rig.StartAsync();

        await using var conn = await RabbitTestEnv.ConnectAsync(rig.Rabbit);
        await using var ch = await conn.CreateChannelAsync();
        var props = new BasicProperties { Persistent = true, MessageId = "poison-1" };
        await ch.BasicPublishAsync(
            rig.Rabbit.Exchange,
            rig.Rabbit.RoutingKey,
            false,
            props,
            Encoding.UTF8.GetBytes("không phải json")
        );

        var dlq = new RabbitDeadLetterQueue(rig.Rabbit);
        IReadOnlyList<DeadLetterEntry> entries = Array.Empty<DeadLetterEntry>();
        await WaitUntilAsync(
            async () =>
            {
                entries = await dlq.ListAsync(10, default);
                return entries.Count == 1;
            },
            TimeSpan.FromSeconds(15)
        );

        Assert.Equal("Unreadable", entries[0].Kind);
        Assert.Equal("workrequest.created", entries[0].OriginalRoutingKey);
        Assert.Equal(0, rig.Pipeline.Count);
    }

    [IntegrationFact(Env)]
    public async Task Message_hong_khong_co_MessageId_co_the_tim_va_loai_khoi_DLQ()
    {
        await using var rig = new Rig("1s");
        await rig.StartAsync();

        await using var conn = await RabbitTestEnv.ConnectAsync(rig.Rabbit);
        await using var ch = await conn.CreateChannelAsync();
        var props = new BasicProperties { Persistent = true }; // message lỗi không có ID do producer cũ
        await ch.BasicPublishAsync(
            rig.Rabbit.Exchange,
            rig.Rabbit.RoutingKey,
            false,
            props,
            Encoding.UTF8.GetBytes("invalid json")
        );

        var dlq = new RabbitDeadLetterQueue(rig.Rabbit);
        IReadOnlyList<DeadLetterEntry> entries = Array.Empty<DeadLetterEntry>();
        await WaitUntilAsync(
            async () =>
            {
                entries = await dlq.ListAsync(10, default);
                return entries.Count == 1;
            },
            TimeSpan.FromSeconds(15)
        );

        var entry = Assert.Single(entries);
        Assert.Equal("Unreadable", entry.Kind);
        Assert.True(Guid.TryParse(entry.MessageId, out _)); // không phải "unknown", có thể dùng API admin
        await using (var taken = await dlq.TakeAsync(entry.MessageId, default))
        {
            Assert.NotNull(taken);
            await taken!.AckAsync(default);
        }
        Assert.Empty(await dlq.ListAsync(10, default));
    }

    [IntegrationFact(Env)]
    public async Task DLQ_xem_lay_ra_ack_va_requeue_bao_toan_message()
    {
        var o = RabbitTestEnv.NewOptions();
        try
        {
            await using var conn = await RabbitTestEnv.ConnectAsync(o);
            await using var ch = await conn.CreateChannelAsync();
            await ch.QueueDeclareAsync(
                o.DeadLetterQueue,
                durable: true,
                exclusive: false,
                autoDelete: false
            );
            foreach (var n in new[] { "a", "b", "c" })
            {
                var props = new BasicProperties
                {
                    Persistent = true,
                    MessageId = n,
                    Headers = new Dictionary<string, object?>
                    {
                        [RabbitTopology.DeadReasonHeader] = $"reason-{n}",
                    },
                };
                await ch.BasicPublishAsync(
                    string.Empty,
                    o.DeadLetterQueue,
                    false,
                    props,
                    Encoding.UTF8.GetBytes(
                        JsonSerializer.Serialize(
                            new WorkRequestCreatedEvent(
                                Guid.NewGuid(),
                                DateTime.UtcNow,
                                "c",
                                Guid.NewGuid(),
                                n
                            )
                        )
                    )
                );
            }

            var dlq = new RabbitDeadLetterQueue(o);
            Assert.Equal(3, (await dlq.ListAsync(10, default)).Count);
            Assert.Equal(3, (await dlq.ListAsync(10, default)).Count); // xem không làm mất message

            await using (var taken = await dlq.TakeAsync("b", default))
            {
                Assert.NotNull(taken);
                Assert.Equal("reason-b", taken!.Entry.Reason);
                await taken.RequeueAsync(default);
            }
            Assert.Equal(3, (await dlq.ListAsync(10, default)).Count);

            await using (var taken = await dlq.TakeAsync("b", default))
                await taken!.AckAsync(default);
            Assert.Equal(
                new[] { "a", "c" },
                (await dlq.ListAsync(10, default))
                    .Select(e => e.MessageId)
                    .OrderBy(x => x)
                    .ToArray()
            );
            Assert.Null(await dlq.TakeAsync("khong-co", default));
        }
        finally
        {
            await RabbitTestEnv.CleanupAsync(o);
        }
    }
}
