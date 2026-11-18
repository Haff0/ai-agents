using System.Diagnostics;
using System.Threading.Channels;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Worker;
using Hrm.Worker.Consumers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Hrm.Tests.Messaging;

/// <summary>
/// Mô phỏng trong process: API (tạo request + Outbox) → dispatcher → "broker" cạnh tranh có gửi trùng → 3 Worker
/// (WorkMessageProcessor + RunWorkRequestHandler + lease thật) trên một DB dùng chung. Chứng minh logic "đúng một lần,
/// không mất, không kẹt" ở lớp ứng dụng; KHÔNG thay thế kiểm thử với RabbitMQ/Postgres thật (xem ScaleOutIntegrationTests).
/// </summary>
public class ScaleOutSimulationTests
{
    private readonly ITestOutputHelper _output;

    public ScaleOutSimulationTests(ITestOutputHelper output) => _output = output;

    /// <summary>Broker giả: một hàng đợi, các consumer cạnh tranh nhau; có thể giao trùng như at-least-once.</summary>
    private sealed class FakeBroker : IMessagePublisher
    {
        private readonly Channel<IncomingMessage> _queue =
            Channel.CreateUnbounded<IncomingMessage>();
        private readonly Random _random = new(42);
        private readonly object _gate = new();

        public double DuplicateRate { get; set; }
        public int Published { get; private set; }
        public int DuplicatesInjected { get; private set; }

        public Task PublishAsync(OutboundMessage message, CancellationToken ct)
        {
            var incoming = new IncomingMessage(message.Payload, message.MessageId.ToString(), null);
            _queue.Writer.TryWrite(incoming);
            bool duplicate;
            lock (_gate)
            {
                Published++;
                duplicate = _random.NextDouble() < DuplicateRate;
                if (duplicate)
                    DuplicatesInjected++;
            }
            if (duplicate)
                _queue.Writer.TryWrite(incoming);
            return Task.CompletedTask;
        }

        public void Requeue(IncomingMessage message) => _queue.Writer.TryWrite(message);

        public ValueTask<IncomingMessage> ReadAsync(CancellationToken ct) =>
            _queue.Reader.ReadAsync(ct);
    }

    private static Task ConsumeAsync(
        FakeBroker broker,
        SimulatedWorker worker,
        int prefetch,
        CancellationToken stop,
        Action<DeliveryDecision> onDecision
    )
    {
        var loops = Enumerable
            .Range(0, prefetch)
            .Select(_ =>
                Task.Run(async () =>
                {
                    try
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            var message = await broker.ReadAsync(stop);
                            var decision = await worker.Processor.ProcessAsync(message, stop);
                            onDecision(decision);
                            if (decision.Action is DeliveryAction.Retry or DeliveryAction.Requeue)
                                broker.Requeue(message);
                        }
                    }
                    catch (OperationCanceledException) { }
                })
            );
        return Task.WhenAll(loops);
    }

    [Fact]
    public async Task Tram_request_ba_worker_moi_request_chay_dung_mot_lan_khong_mat_khong_ket()
    {
        const int total = 100;
        const int orphans = 6; // request đang Running ở một Worker đã chết (lease đã hết hạn)
        var dbName = Guid.NewGuid().ToString();
        void AddDb(IServiceCollection s) =>
            s.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));

        var ledger = new ExecutionLedger { Delay = TimeSpan.FromMilliseconds(5) };
        var broker = new FakeBroker { DuplicateRate = 0.3 };
        await using var w1 = new SimulatedWorker("worker-1", AddDb, ledger);
        await using var w2 = new SimulatedWorker("worker-2", AddDb, ledger);
        await using var w3 = new SimulatedWorker("worker-3", AddDb, ledger);

        // "API": tạo request qua handler thật (ghi request + outbox cùng một lần lưu).
        var ids = new List<Guid>();
        for (var i = 0; i < total; i++)
        {
            await using var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options
            );
            var handler = new CreateWorkRequestHandler(
                new WorkRepository(db),
                new EfEventOutbox(db)
            );
            ids.Add(
                await handler.HandleAsync(
                    new CreateWorkRequestCommand($"t{i}", "d"),
                    $"corr-{i}",
                    default
                )
            );
        }

        // Request mồ côi của một Worker đã chết: không có sự kiện nào trong broker, chỉ reaper cứu được.
        await using (
            var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options
            )
        )
        {
            for (var i = 0; i < orphans; i++)
            {
                var w = new WorkRequest(Guid.NewGuid(), $"orphan{i}", "d");
                w.MarkRunning("worker-dead", DateTime.UtcNow.AddMinutes(-5));
                db.WorkRequests.Add(w);
                ids.Add(w.Id);
            }
            await db.SaveChangesAsync();
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var decisions = new System.Collections.Concurrent.ConcurrentBag<DeliveryDecision>();
        var sw = Stopwatch.StartNew();

        // Dispatcher: đọc Outbox → "broker".
        var dispatcher = Task.Run(async () =>
        {
            var options = new OutboxOptions { BatchSize = 20 };
            while (!cts.IsCancellationRequested)
            {
                await using var db = new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options
                );
                var n = await new OutboxProcessor(db, broker, options).DispatchBatchAsync(
                    cts.Token
                );
                if (n == 0)
                    await Task.Delay(10, cts.Token);
            }
        });

        // Reaper (chạy trong mọi Worker thật; ở đây một vòng lặp là đủ).
        var reaper = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                await w1.LeaseStore.ReclaimExpiredAsync(3, 50, cts.Token);
                await Task.Delay(50, cts.Token);
            }
        });

        var consumers = Task.WhenAll(
            ConsumeAsync(broker, w1, 4, cts.Token, decisions.Add),
            ConsumeAsync(broker, w2, 4, cts.Token, decisions.Add),
            ConsumeAsync(broker, w3, 4, cts.Token, decisions.Add)
        );

        // Chờ tất cả Completed (không treo: có hạn 60s).
        while (!cts.IsCancellationRequested)
        {
            await using var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options
            );
            var done = await db.WorkRequests.CountAsync(
                x => x.Status == WorkRequestStatus.Completed,
                cts.Token
            );
            if (done == ids.Count)
                break;
            await Task.Delay(20, cts.Token);
        }
        sw.Stop();
        Assert.False(
            cts.IsCancellationRequested,
            "Hết 60s mà chưa xong: có request bị mất hoặc kẹt."
        );

        cts.Cancel();
        try
        {
            await Task.WhenAll(dispatcher, reaper, consumers);
        }
        catch (OperationCanceledException) { }

        // Đúng một lần: mỗi request đúng một lần chạy pipeline, kể cả khi bị gửi trùng.
        Assert.Equal(ids.Count, ledger.Runs.Count);
        Assert.All(ids, id => Assert.Equal(1, ledger.Runs[id]));
        Assert.Equal(ids.Count, ledger.TotalRuns);

        await using var check = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options
        );
        Assert.Equal(
            ids.Count,
            await check.WorkRequests.CountAsync(x => x.Status == WorkRequestStatus.Completed)
        );
        Assert.Equal(
            0,
            await check.WorkRequests.CountAsync(x => x.Status != WorkRequestStatus.Completed)
        );
        Assert.True(
            await check
                .WorkRequests.Where(x => x.Title.StartsWith("orphan"))
                .AllAsync(x => x.Attempts == 2),
            "Request mồ côi phải được nhận lại đúng một lần sau lần chạy bị bỏ."
        );

        var perWorker = string.Join(
            ", ",
            ledger.RunsPerWorker().OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")
        );
        _output.WriteLine(
            $"[mô phỏng trong process, KHÔNG phải RabbitMQ/Postgres thật] {ids.Count} request / 3 worker x prefetch 4: "
                + $"{sw.Elapsed.TotalSeconds:0.00}s = {ids.Count / sw.Elapsed.TotalSeconds:0.0} request/s; "
                + $"phát {broker.Published} message, chèn trùng {broker.DuplicatesInjected}; "
                + $"quyết định: ack={decisions.Count(d => d.Action == DeliveryAction.Ack)}, retry={decisions.Count(d => d.Action == DeliveryAction.Retry)}, "
                + $"dlq={decisions.Count(d => d.Action == DeliveryAction.DeadLetter)}; chia việc: {perWorker}"
        );
    }

    [Fact]
    public async Task Hai_worker_cung_nhan_cung_mot_message_gui_trung_dong_thoi_chi_chay_mot_lan()
    {
        var dbName = Guid.NewGuid().ToString();
        void AddDb(IServiceCollection s) =>
            s.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
        var ledger = new ExecutionLedger { Delay = TimeSpan.FromMilliseconds(50) };
        await using var w1 = new SimulatedWorker("worker-1", AddDb, ledger);
        await using var w2 = new SimulatedWorker("worker-2", AddDb, ledger);

        Guid id;
        await using (
            var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options
            )
        )
        {
            var w = new WorkRequest(Guid.NewGuid(), "t", "d");
            db.WorkRequests.Add(w);
            await db.SaveChangesAsync();
            id = w.Id;
        }

        var eventId = Guid.NewGuid();
        var body = System.Text.Json.JsonSerializer.Serialize(
            new Hrm.Contracts.Events.WorkRequestCreatedEvent(eventId, DateTime.UtcNow, "c", id, "t")
        );
        var message = new IncomingMessage(body, eventId.ToString(), null);

        // Cả hai Worker nhận đúng cùng một message (giao trùng) ở cùng một thời điểm.
        var results = await Task.WhenAll(
            Task.Run(() => w1.Processor.ProcessAsync(message, default)),
            Task.Run(() => w2.Processor.ProcessAsync(message, default))
        );

        Assert.All(results, r => Assert.Equal(DeliveryAction.Ack, r.Action));
        Assert.Equal(1, ledger.Runs[id]);
    }
}
