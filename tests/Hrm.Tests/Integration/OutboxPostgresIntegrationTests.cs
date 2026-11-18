using Hrm.Contracts.Events;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Integration;

/// <summary>
/// Chạy trên Postgres thật (HRM_TEST_POSTGRES, cần quyền CREATEDB): kiểm chứng <c>FOR UPDATE SKIP LOCKED</c>
/// khiến nhiều dispatcher chạy song song không gửi trùng. Provider InMemory không có khoá hàng nên không chứng minh được điều này.
/// </summary>
public class OutboxPostgresIntegrationTests
{
    private const string Env = PostgresTestDatabase.Env;

    [IntegrationFact(Env)]
    public async Task Ba_dispatcher_song_song_gui_moi_message_dung_mot_lan()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        const int total = 200;

        await using (var seed = pg.NewContext())
        {
            var outbox = new EfEventOutbox(seed);
            for (var i = 0; i < total; i++)
                outbox.Enqueue(
                    new WorkRequestCreatedEvent(
                        Guid.NewGuid(),
                        DateTime.UtcNow,
                        "c",
                        Guid.NewGuid(),
                        $"t{i}"
                    )
                );
            await seed.SaveChangesAsync();
        }

        var publisher = new ScriptedPublisher { Latency = TimeSpan.FromMilliseconds(3) };
        var options = new OutboxOptions { BatchSize = 15 };

        async Task RunDispatcherAsync()
        {
            while (true)
            {
                await using var db = pg.NewContext();
                var n = await new OutboxProcessor(db, publisher, options).DispatchBatchAsync(
                    default
                );
                if (n == 0)
                    return;
            }
        }

        await Task.WhenAll(RunDispatcherAsync(), RunDispatcherAsync(), RunDispatcherAsync());

        Assert.Equal(total, publisher.Sent.Count);
        Assert.Equal(total, publisher.Sent.Select(m => m.MessageId).Distinct().Count());
        await using var check = pg.NewContext();
        Assert.Equal(
            total,
            await check.Set<OutboxMessage>().CountAsync(x => x.ProcessedUtc != null)
        );
    }

    [IntegrationFact(Env)]
    public async Task Request_va_outbox_cung_commit_tren_postgres_that()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var id = Guid.NewGuid();

        await using (var db = pg.NewContext())
        {
            var repo = new Hrm.Infrastructure.Repositories.WorkRepository(db);
            var handler =
                new Hrm.Application.Features.WorkRequests.CreateWorkRequest.CreateWorkRequestHandler(
                    repo,
                    new EfEventOutbox(db)
                );
            id = await handler.HandleAsync(
                new Hrm.Application.Features.WorkRequests.CreateWorkRequest.CreateWorkRequestCommand(
                    "t",
                    "d"
                ),
                "c",
                default
            );
        }

        await using var check = pg.NewContext();
        Assert.True(await check.WorkRequests.AnyAsync(x => x.Id == id));
        var row = await check.Set<OutboxMessage>().SingleAsync();
        Assert.Contains(id.ToString(), row.Payload);
    }
}
