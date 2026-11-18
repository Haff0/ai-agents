using Hrm.Application.Abstractions.Retention;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Retention;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Integration;

/// <summary>
/// Chạy trên Postgres thật (HRM_TEST_POSTGRES, cần quyền CREATEDB). Kiểm chứng điều provider InMemory không có:
/// cột <c>PurgedAt</c> và index một phần do migration tạo ra, truy vấn con theo trạng thái, và advisory lock giữa hai kết nối.
/// </summary>
[Collection("Retention")]
public class RetentionPostgresIntegrationTests
{
    private const string Env = PostgresTestDatabase.Env;

    private static RetentionCleaner NewCleaner(
        PostgresTestDatabase pg,
        IEnumerable<IRetentionTarget>? targets = null,
        int hardDeleteDays = 0
    ) =>
        new(
            pg.NewContext(),
            Options.Create(
                new RetentionOptions
                {
                    HardDeleteDays = hardDeleteDays,
                    BatchSize = 2,
                    BatchPauseMilliseconds = 0,
                }
            ),
            targets ?? Array.Empty<IRetentionTarget>()
        );

    private static async Task<Guid> SeedAsync(
        PostgresTestDatabase pg,
        WorkRequestStatus status,
        int runs
    )
    {
        await using var db = pg.NewContext();
        var w = new WorkRequest(Guid.NewGuid(), "t", "mô tả");
        if (status != WorkRequestStatus.Queued)
            w.MarkRunning();
        if (status == WorkRequestStatus.Completed)
            w.MarkCompleted("ok");
        db.WorkRequests.Add(w);
        for (var i = 0; i < runs; i++)
        {
            var run = AgentRun.Start(w.Id, "claude", "sonnet", "T2", $"WP-{i}");
            if (status == WorkRequestStatus.Completed)
                run.Complete("{\"r\":1}");
            db.AgentRuns.Add(run);
        }

        await db.SaveChangesAsync();
        return w.Id;
    }

    private static async Task BackdateAsync(PostgresTestDatabase pg, int days)
    {
        await using var db = pg.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            $"UPDATE \"WorkRequests\" SET \"UpdatedUtc\" = \"UpdatedUtc\" - interval '{days} days'; "
                + $"UPDATE \"AgentRuns\" SET \"EndedUtc\" = \"EndedUtc\" - interval '{days} days';"
        );
    }

    [IntegrationFact(Env)]
    public async Task Don_tren_Postgres_that_xoa_noi_dung_giu_metadata_khong_dung_request_dang_chay_va_chay_lai_la_no_op()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var done = await SeedAsync(pg, WorkRequestStatus.Completed, runs: 3);
        var running = await SeedAsync(pg, WorkRequestStatus.Running, runs: 1);
        await BackdateAsync(pg, 400);

        var first = await NewCleaner(pg).RunOnceAsync(default);
        var second = await NewCleaner(pg).RunOnceAsync(default);

        Assert.Equal(RetentionRunState.Completed, first.State);
        Assert.Equal((3, 1), (first.RunContentsPurged, first.RequestContentsPurged)); // lô 2 → cần 2 vòng cho 3 run
        Assert.Equal(0, second.TotalAffected);

        await using var db = pg.NewContext();
        var purged = await db.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == done);
        Assert.NotNull(purged.PurgedAt);
        Assert.Equal(string.Empty, purged.Description);
        Assert.Null(purged.Summary);
        Assert.Equal("t", purged.Title);
        var kept = await db.WorkRequests.AsNoTracking().SingleAsync(x => x.Id == running);
        Assert.Null(kept.PurgedAt);
        Assert.Equal("mô tả", kept.Description);
        Assert.All(
            await db.AgentRuns.AsNoTracking().Where(r => r.WorkRequestId == done).ToListAsync(),
            r =>
            {
                Assert.NotNull(r.PurgedAt);
                Assert.Null(r.ResultJson);
                Assert.Equal("claude", r.Cli);
            }
        );
        Assert.Null(
            (
                await db.AgentRuns.AsNoTracking().SingleAsync(r => r.WorkRequestId == running)
            ).PurgedAt
        );
    }

    [IntegrationFact(Env)]
    public async Task Xoa_cung_tren_Postgres_chi_xoa_request_da_danh_dau_du_han_kem_run()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        var victim = await SeedAsync(pg, WorkRequestStatus.Completed, runs: 2);
        var other = await SeedAsync(pg, WorkRequestStatus.Queued, runs: 0);
        await BackdateAsync(pg, 400);
        await NewCleaner(pg, hardDeleteDays: 30).RunOnceAsync(default); // đánh dấu dọn (PurgedAt = bây giờ)

        await using (var db = pg.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"WorkRequests\" SET \"PurgedAt\" = \"PurgedAt\" - interval '31 days' WHERE \"PurgedAt\" IS NOT NULL"
            );
        }

        var report = await NewCleaner(pg, hardDeleteDays: 30).RunOnceAsync(default);

        Assert.Equal((1, 2), (report.RequestsDeleted, report.RunsDeleted));
        await using var check = pg.NewContext();
        Assert.False(await check.WorkRequests.AnyAsync(x => x.Id == victim));
        Assert.Equal(0, await check.AgentRuns.CountAsync(r => r.WorkRequestId == victim));
        Assert.True(await check.WorkRequests.AnyAsync(x => x.Id == other));
    }

    [IntegrationFact(Env)]
    public async Task Hai_bo_don_tren_hai_ket_noi_chi_mot_cai_thang_advisory_lock()
    {
        await using var pg = await PostgresTestDatabase.CreateMigratedAsync();
        await SeedAsync(pg, WorkRequestStatus.Completed, runs: 1);
        await BackdateAsync(pg, 400);
        var blocker = new BlockingTarget();

        var first = NewCleaner(pg, new[] { blocker }).RunOnceAsync(default);
        await blocker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));

        var second = await NewCleaner(pg).RunOnceAsync(default);
        Assert.Equal(RetentionRunState.LockHeld, second.State);

        blocker.Release.SetResult();
        var firstReport = await first.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(RetentionRunState.Completed, firstReport.State);

        // Khoá đã nhả (kể cả khi kết nối trả về pool): lượt kế tiếp chạy được.
        Assert.Equal(
            RetentionRunState.Completed,
            (await NewCleaner(pg).RunOnceAsync(default)).State
        );
    }

    private sealed class BlockingTarget : IRetentionTarget
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => "blocking";

        public async Task<int> PurgeAsync(RetentionContext context, CancellationToken ct)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return 0;
        }
    }
}
