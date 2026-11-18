using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Leasing;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Leasing;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Tests.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Integration;

/// <summary>
/// Chạy trên Postgres thật (HRM_TEST_POSTGRES, cần quyền CREATEDB), schema do chuỗi migration tạo ra.
/// Kiểm chứng các đường SQL mà provider InMemory không có: UPDATE có điều kiện (token đồng thời), ExecuteUpdate gia hạn lease.
/// </summary>
public class LeasePostgresIntegrationTests
{
    private const string Env = PostgresTestDatabase.Env;

    private sealed class Rig : IAsyncDisposable
    {
        public PostgresTestDatabase Pg { get; }
        public ManualTimeProvider Time { get; } =
            new(new DateTimeOffset(DateTime.UtcNow, TimeSpan.Zero));
        public ServiceProvider Services { get; }
        public WorkLeaseStore Store { get; }

        public Rig(PostgresTestDatabase pg)
        {
            Pg = pg;
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<AppDbContext>(o => o.UseNpgsql(pg.ConnectionString));
            services.AddScoped<IEventOutbox>(sp => new EfEventOutbox(
                sp.GetRequiredService<AppDbContext>(),
                Time
            ));
            Services = services.BuildServiceProvider();
            Store = new WorkLeaseStore(Services.GetRequiredService<IServiceScopeFactory>(), Time);
        }

        public async Task<Guid> SeedAsync()
        {
            await using var db = Pg.NewContext();
            var w = new WorkRequest(Guid.NewGuid(), "t", "d");
            db.WorkRequests.Add(w);
            await db.SaveChangesAsync();
            return w.Id;
        }

        public async Task<WorkRequest> LoadAsync(Guid id)
        {
            await using var db = Pg.NewContext();
            return await db.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == id);
        }

        public RunWorkRequestHandler Worker(
            string owner,
            WorkMessageProcessorTests.FlakyState? state = null
        )
        {
            IWorkRepository repo = new WorkRepository(Pg.NewContext());
            if (state is not null)
                repo = new WorkMessageProcessorTests.FlakyRepository(repo, state);
            return new RunWorkRequestHandler(
                repo,
                new RunCancellationRegistry(),
                Store,
                new LeaseOptions { OwnerId = owner },
                Time
            );
        }

        public async ValueTask DisposeAsync()
        {
            await Services.DisposeAsync();
            await Pg.DisposeAsync();
        }
    }

    [IntegrationFact(Env)]
    public async Task Renew_ExecuteUpdate_ghi_cot_lease_khong_doi_Version_va_chi_dung_chu_so_huu()
    {
        await using var rig = new Rig(await PostgresTestDatabase.CreateMigratedAsync());
        var id = await rig.SeedAsync();
        await using (var db = rig.Pg.NewContext())
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == id);
            w.MarkRunning("worker-A", rig.Time.GetUtcNow().UtcDateTime.AddSeconds(30));
            await db.SaveChangesAsync();
        }
        var before = await rig.LoadAsync(id);

        Assert.False(await rig.Store.RenewAsync(id, "worker-B", TimeSpan.FromSeconds(60), default));
        Assert.True(await rig.Store.RenewAsync(id, "worker-A", TimeSpan.FromSeconds(60), default));

        var after = await rig.LoadAsync(id);
        Assert.Equal(before.Version, after.Version);
        Assert.True(after.LeaseExpiresUtc > before.LeaseExpiresUtc);
    }

    [IntegrationFact(Env)]
    public async Task Hai_worker_tranh_nhan_viec_tren_postgres_chi_mot_nguoi_thang()
    {
        await using var rig = new Rig(await PostgresTestDatabase.CreateMigratedAsync());
        var id = await rig.SeedAsync();
        using var barrier = new Barrier(2);

        WorkMessageProcessorTests.FlakyState Racing()
        {
            var fired = 0;
            return new WorkMessageProcessorTests.FlakyState
            {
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
            await Task.Delay(100);
            return "done";
        };

        await Task.WhenAll(
            Task.Run(() => rig.Worker("A", Racing()).HandleAsync(id, run, default)),
            Task.Run(() => rig.Worker("B", Racing()).HandleAsync(id, run, default))
        );

        Assert.Equal(1, executions);
        Assert.Equal(WorkRequestStatus.Completed, (await rig.LoadAsync(id)).Status);
    }

    [IntegrationFact(Env)]
    public async Task Reaper_thu_hoi_lease_het_han_va_phat_su_kien_cung_transaction_tren_postgres()
    {
        await using var rig = new Rig(await PostgresTestDatabase.CreateMigratedAsync());
        var id = await rig.SeedAsync();
        await using (var db = rig.Pg.NewContext())
        {
            var w = await db.WorkRequests.SingleAsync(x => x.Id == id);
            w.MarkRunning("worker-dead", rig.Time.GetUtcNow().UtcDateTime.AddSeconds(60));
            db.AgentRuns.Add(AgentRun.Start(id, "claude", "m", "T2"));
            await db.SaveChangesAsync();
        }

        rig.Time.Advance(TimeSpan.FromSeconds(61));
        var reclaimed = Assert.Single(await rig.Store.ReclaimExpiredAsync(3, 50, default));

        Assert.Equal(Hrm.Domain.Tasks.LeaseExpiryOutcome.Requeued, reclaimed.Outcome);
        await using var check = rig.Pg.NewContext();
        Assert.Equal(
            WorkRequestStatus.Queued,
            (await check.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == id)).Status
        );
        Assert.Single(await check.Set<OutboxMessage>().AsNoTracking().ToListAsync());
        Assert.Equal(
            AgentRunStatus.Failed,
            (await check.AgentRuns.AsNoTracking().SingleAsync()).Status
        );
    }
}
