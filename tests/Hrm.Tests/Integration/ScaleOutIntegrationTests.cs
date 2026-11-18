using System.Diagnostics;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Tests.Messaging;
using Hrm.Worker;
using Hrm.Worker.Consumers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Hrm.Tests.Integration;

/// <summary>
/// Kiểm thử mở rộng ngang trên hạ tầng THẬT (cần cả HRM_TEST_POSTGRES và HRM_TEST_RABBIT_HOST):
/// 100 request, 3 Worker (consumer thật, prefetch 2), 2 dispatcher Outbox song song, publisher confirms.
/// Không chạy được ở máy không có Postgres/RabbitMQ nên tự Skip; CI job "integration" chạy thật.
/// Số liệu thông lượng thật chỉ có khi chạy ở đây hoặc trong CI (xem documentation/operations/messaging-operations.md).
/// </summary>
public class ScaleOutIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public ScaleOutIntegrationTests(ITestOutputHelper output) => _output = output;

    [IntegrationFact(PostgresTestDatabase.Env, RabbitTestEnv.HostEnv)]
    public async Task Tram_request_ba_worker_that_moi_request_chay_dung_mot_lan()
    {
        const int total = 100;
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var rabbit = RabbitTestEnv.NewOptions("1s,1s");
        var ledger = new ExecutionLedger { Delay = TimeSpan.FromMilliseconds(50) };
        var consumers = new List<RabbitEventConsumer>();
        var workers = new List<SimulatedWorker>();

        try
        {
            for (var i = 1; i <= 3; i++)
            {
                var worker = new SimulatedWorker(
                    $"worker-{i}",
                    s => s.AddDbContext<AppDbContext>(o => o.UseNpgsql(pg.ConnectionString)),
                    ledger,
                    rabbit
                );
                workers.Add(worker);
                var consumer = new RabbitEventConsumer(
                    NullLogger<RabbitEventConsumer>.Instance,
                    rabbit,
                    new WorkerOptions { MaxConcurrentRuns = 2, ShutdownGraceSeconds = 10 },
                    new RabbitConnectionFactory(),
                    worker.Services.GetRequiredService<IServiceScopeFactory>(),
                    worker.Processor,
                    new WorkerStatus()
                );
                consumers.Add(consumer);
                await consumer.StartAsync(default);
            }

            // "API": tạo request + Outbox cùng transaction trên Postgres thật.
            var ids = new List<Guid>();
            for (var i = 0; i < total; i++)
            {
                await using var db = pg.NewContext();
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

            // Hai dispatcher song song (SKIP LOCKED) gửi lên RabbitMQ thật có publisher confirms.
            var sw = Stopwatch.StartNew();
            await using var bus = RabbitMqEventBus.Create(rabbit);
            async Task DispatchAsync()
            {
                while (true)
                {
                    await using var db = pg.NewContext();
                    var n = await new OutboxProcessor(
                        db,
                        bus,
                        new OutboxOptions { BatchSize = 25 }
                    ).DispatchBatchAsync(default);
                    if (n == 0)
                        return;
                }
            }
            await Task.WhenAll(DispatchAsync(), DispatchAsync());

            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (DateTime.UtcNow < deadline)
            {
                await using var db = pg.NewContext();
                if (
                    await db.WorkRequests.CountAsync(x => x.Status == WorkRequestStatus.Completed)
                    == total
                )
                    break;
                await Task.Delay(100);
            }
            sw.Stop();

            await using var check = pg.NewContext();
            Assert.Equal(
                total,
                await check.WorkRequests.CountAsync(x => x.Status == WorkRequestStatus.Completed)
            );
            Assert.Equal(total, ledger.Runs.Count);
            Assert.All(ids, id => Assert.Equal(1, ledger.Runs[id]));
            Assert.Equal(
                total,
                await check.Set<OutboxMessage>().CountAsync(x => x.ProcessedUtc != null)
            );

            var perWorker = string.Join(
                ", ",
                ledger.RunsPerWorker().OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")
            );
            _output.WriteLine(
                $"[RabbitMQ + Postgres thật] {total} request / 3 worker x prefetch 2, run giả 50ms: "
                    + $"{sw.Elapsed.TotalSeconds:0.00}s = {total / sw.Elapsed.TotalSeconds:0.0} request/s; chia việc: {perWorker}"
            );
        }
        finally
        {
            foreach (var consumer in consumers)
            {
                try
                {
                    await consumer.StopAsync(default);
                }
                catch
                { /* đã dừng */
                }
                consumer.Dispose();
            }
            foreach (var worker in workers)
                await worker.DisposeAsync();
            await RabbitTestEnv.CleanupAsync(rabbit);
        }
    }
}
