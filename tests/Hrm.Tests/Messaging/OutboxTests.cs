using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Messaging;

public class OutboxTests
{
    private static AppDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options);

    private static OutboxOptions Options() =>
        new()
        {
            BackoffBaseSeconds = 1,
            MaxBackoffSeconds = 30,
            BatchSize = 50,
        };

    private static async Task<Guid> CreateRequestAsync(string dbName, ManualTimeProvider time)
    {
        await using var db = NewDb(dbName);
        var handler = new CreateWorkRequestHandler(
            new WorkRepository(db),
            new EfEventOutbox(db, time)
        );
        return await handler.HandleAsync(new CreateWorkRequestCommand("t", "d"), "corr", default);
    }

    private static async Task EnqueueDirectAsync(string dbName, ManualTimeProvider time, int count)
    {
        await using var db = NewDb(dbName);
        var outbox = new EfEventOutbox(db, time);
        for (var i = 0; i < count; i++)
        {
            outbox.Enqueue(
                new WorkRequestCreatedEvent(
                    Guid.NewGuid(),
                    time.GetUtcNow().UtcDateTime,
                    "c",
                    Guid.NewGuid(),
                    $"t{i}"
                )
            );
            time.Advance(TimeSpan.FromMilliseconds(1)); // thứ tự CreatedUtc xác định
        }
        await db.SaveChangesAsync();
    }

    private static async Task<List<OutboxMessage>> RowsAsync(string dbName)
    {
        await using var db = NewDb(dbName);
        return await db.Set<OutboxMessage>()
            .AsNoTracking()
            .OrderBy(x => x.CreatedUtc)
            .ToListAsync();
    }

    [Fact]
    public async Task Create_ghi_WorkRequest_va_outbox_trong_cung_mot_lan_luu()
    {
        var name = Guid.NewGuid().ToString();
        var time = new ManualTimeProvider();

        var id = await CreateRequestAsync(name, time);

        await using var db = NewDb(name);
        Assert.Equal(
            WorkRequestStatus.Queued,
            (await db.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == id)).Status
        );
        var row = Assert.Single(await RowsAsync(name));
        Assert.Null(row.ProcessedUtc);
        Assert.Equal("workrequest.created", row.RoutingKey);
        Assert.Equal(nameof(WorkRequestCreatedEvent), row.Type);
        Assert.Equal("corr", row.CorrelationId);
        var evt = JsonSerializer.Deserialize<WorkRequestCreatedEvent>(row.Payload)!;
        Assert.Equal(id, evt.WorkRequestId);
        Assert.Equal(row.Id, evt.EventId); // MessageId trên broker = EventId = khoá Inbox
    }

    [Fact]
    public async Task Enqueue_khong_tu_luu_sự_kien_neu_repository_khong_luu()
    {
        var name = Guid.NewGuid().ToString();
        await using (var db = NewDb(name))
        {
            new EfEventOutbox(db).Enqueue(
                new WorkRequestCreatedEvent(
                    Guid.NewGuid(),
                    DateTime.UtcNow,
                    "c",
                    Guid.NewGuid(),
                    "t"
                )
            );
            // không SaveChanges: giống như transaction nghiệp vụ bị huỷ
        }

        Assert.Empty(await RowsAsync(name));
    }

    [Fact]
    public async Task Cancel_va_Retry_cung_ghi_outbox_cung_thay_doi_trang_thai()
    {
        var name = Guid.NewGuid().ToString();
        var time = new ManualTimeProvider();
        var id = Guid.NewGuid();
        await using (var seed = NewDb(name))
        {
            var w = new WorkRequest(id, "t", "d");
            w.MarkRunning();
            seed.WorkRequests.Add(w);
            await seed.SaveChangesAsync();
        }

        await using (var db = NewDb(name))
        {
            var cancel = new CancelWorkRequestHandler(
                new WorkRepository(db),
                new EfEventOutbox(db, time)
            );
            Assert.Equal(
                LifecycleOutcome.Ok,
                (await cancel.HandleAsync(id, "c1", default)).Outcome
            );
        }

        await using (var db = NewDb(name))
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == id);
            w.MarkCancelled();
            await db.SaveChangesAsync();
        }

        await using (var db = NewDb(name))
        {
            var retry = new RetryWorkRequestHandler(
                new WorkRepository(db),
                new EfEventOutbox(db, time)
            );
            Assert.Equal(
                LifecycleOutcome.Ok,
                (await retry.HandleAsync(id, RetryMode.Requeue, "c2", default)).Outcome
            );
        }

        var rows = await RowsAsync(name);
        Assert.Equal(2, rows.Count);
        Assert.Contains(
            rows,
            r => r.RoutingKey == "workrequest.cancelrequested" && r.CorrelationId == "c1"
        );
        Assert.Contains(
            rows,
            r => r.RoutingKey == "workrequest.created" && r.CorrelationId == "c2"
        );
    }

    [Fact]
    public async Task Broker_sap_sau_commit_thi_giu_message_va_gui_lai_dung_mot_lan_khi_broker_len()
    {
        var name = Guid.NewGuid().ToString();
        var time = new ManualTimeProvider();
        await CreateRequestAsync(name, time); // DB đã commit, broker đang sập
        var publisher = new ScriptedPublisher { BrokerUp = false };

        await using (var db = NewDb(name))
            Assert.Equal(
                0,
                await new OutboxProcessor(db, publisher, Options(), time).DispatchBatchAsync(
                    default
                )
            );

        var row = Assert.Single(await RowsAsync(name));
        Assert.Null(row.ProcessedUtc);
        Assert.Equal(1, row.Attempts);
        Assert.Contains("broker down", row.LastError);
        Assert.Equal(time.GetUtcNow().UtcDateTime + TimeSpan.FromSeconds(1), row.NextAttemptUtc);

        // Chưa tới hạn backoff: không thử lại (không dội broker đang sập).
        await using (var db = NewDb(name))
            await new OutboxProcessor(db, publisher, Options(), time).DispatchBatchAsync(default);
        Assert.Equal(1, publisher.Attempts);

        // Broker lên lại, qua hạn backoff: gửi đúng một lần.
        publisher.BrokerUp = true;
        time.Advance(TimeSpan.FromSeconds(2));
        await using (var db = NewDb(name))
            Assert.Equal(
                1,
                await new OutboxProcessor(db, publisher, Options(), time).DispatchBatchAsync(
                    default
                )
            );
        await using (var db = NewDb(name))
            Assert.Equal(
                0,
                await new OutboxProcessor(db, publisher, Options(), time).DispatchBatchAsync(
                    default
                )
            );

        Assert.Single(publisher.Sent);
        var after = Assert.Single(await RowsAsync(name));
        Assert.NotNull(after.ProcessedUtc);
        Assert.Null(after.LastError);
    }

    [Fact]
    public async Task Hai_dispatcher_noi_tiep_khong_gui_trung_message_da_gui()
    {
        var name = Guid.NewGuid().ToString();
        var time = new ManualTimeProvider();
        await EnqueueDirectAsync(name, time, 10);
        var publisher = new ScriptedPublisher();
        var options = new OutboxOptions { BatchSize = 4 };

        var total = 0;
        for (var i = 0; i < 6; i++)
        {
            // Luân phiên hai "instance" dùng hai DbContext khác nhau.
            await using var db = NewDb(name);
            total += await new OutboxProcessor(db, publisher, options, time).DispatchBatchAsync(
                default
            );
        }

        Assert.Equal(10, total);
        Assert.Equal(10, publisher.Sent.Select(m => m.MessageId).Distinct().Count());
        Assert.Equal(10, publisher.Sent.Count);
    }

    [Fact]
    public async Task Message_doc_khong_chan_hang_doi_con_loi_ha_tang_thi_dung_ca_lo()
    {
        var name = Guid.NewGuid().ToString();
        var time = new ManualTimeProvider();
        await EnqueueDirectAsync(name, time, 3);
        var rows = await RowsAsync(name);
        var publisher = new ScriptedPublisher();
        publisher.Unroutable.Add(rows[0].Id); // message đầu "độc"

        await using (var db = NewDb(name))
            Assert.Equal(
                2,
                await new OutboxProcessor(db, publisher, Options(), time).DispatchBatchAsync(
                    default
                )
            );

        var after = await RowsAsync(name);
        Assert.Null(after[0].ProcessedUtc);
        Assert.Contains("no queue bound", after[0].LastError);
        Assert.NotNull(after[1].ProcessedUtc);
        Assert.NotNull(after[2].ProcessedUtc);

        // Lỗi hạ tầng: chỉ thử một message rồi dừng lô.
        var name2 = Guid.NewGuid().ToString();
        await EnqueueDirectAsync(name2, time, 3);
        var down = new ScriptedPublisher { BrokerUp = false };
        await using (var db = NewDb(name2))
            Assert.Equal(
                0,
                await new OutboxProcessor(db, down, Options(), time).DispatchBatchAsync(default)
            );
        Assert.Equal(1, down.Attempts);
    }

    [Fact]
    public void Backoff_tang_gap_doi_va_bi_chan_tren()
    {
        var o = new OutboxOptions { BackoffBaseSeconds = 1, MaxBackoffSeconds = 30 };
        Assert.Equal(TimeSpan.FromSeconds(1), o.BackoffFor(1));
        Assert.Equal(TimeSpan.FromSeconds(2), o.BackoffFor(2));
        Assert.Equal(TimeSpan.FromSeconds(8), o.BackoffFor(4));
        Assert.Equal(TimeSpan.FromSeconds(30), o.BackoffFor(50));
    }

    [Fact]
    public async Task Purge_don_ban_ghi_da_gui_qua_han_luu_giu_va_giu_ban_ghi_chua_gui()
    {
        var name = Guid.NewGuid().ToString();
        var time = new ManualTimeProvider();
        var options = new OutboxOptions { RetentionDays = 7 };
        await EnqueueDirectAsync(name, time, 3);
        var publisher = new ScriptedPublisher();
        publisher.Unroutable.Add((await RowsAsync(name))[2].Id); // một message không gửi được, giữ nguyên

        await using (var db = NewDb(name))
            await new OutboxProcessor(db, publisher, options, time).DispatchBatchAsync(default);

        time.Advance(TimeSpan.FromDays(3));
        await using (var db = NewDb(name))
            Assert.Equal(
                0,
                await new OutboxProcessor(db, publisher, options, time).PurgeAsync(default)
            );

        time.Advance(TimeSpan.FromDays(5));
        await using (var db = NewDb(name))
            Assert.Equal(
                2,
                await new OutboxProcessor(db, publisher, options, time).PurgeAsync(default)
            );

        var left = Assert.Single(await RowsAsync(name));
        Assert.Null(left.ProcessedUtc);
    }

    [Fact]
    public async Task Dispatcher_qua_DI_dua_su_kien_tu_outbox_toi_bus()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Outbox:Enabled"] = "false", // không tự chạy nền; test gọi RunOnceAsync
                }
            )
            .Build();
        var dbName = Guid.NewGuid().ToString();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddScoped<IWorkRepository, WorkRepository>();
        services.AddScoped<CreateWorkRequestHandler>();
        services.AddMessaging(config);
        await using var sp = services.BuildServiceProvider();

        Guid id;
        using (var scope = sp.CreateScope())
            id = await scope
                .ServiceProvider.GetRequiredService<CreateWorkRequestHandler>()
                .HandleAsync(new CreateWorkRequestCommand("t", "d"), "c", default);

        var dispatcher = new OutboxDispatcher(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<OutboxOptions>(),
            TimeProvider.System,
            NullLogger<OutboxDispatcher>.Instance
        );
        Assert.Equal(1, await dispatcher.RunOnceAsync(default));

        var sent = Assert.Single(sp.GetRequiredService<InMemoryEventBus>().Published);
        Assert.Contains(id.ToString(), sent.Payload);
        Assert.Equal(0, await dispatcher.RunOnceAsync(default));
    }
}
