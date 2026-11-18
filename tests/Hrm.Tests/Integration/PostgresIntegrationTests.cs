using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Integration;

/// <summary>Chạy trên Postgres thật; cần biến HRM_TEST_POSTGRES (connection string).</summary>
public class PostgresIntegrationTests
{
    private const string Env = "HRM_TEST_POSTGRES";

    private static AppDbContext NewDb() =>
        new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(Environment.GetEnvironmentVariable(Env))
                .Options
        );

    [IntegrationFact(Env)]
    public async Task Schema_tao_duoc_va_repository_round_trip_tren_postgres_that()
    {
        using (var db = NewDb())
            await db.Database.EnsureCreatedAsync();

        var id = Guid.NewGuid();
        using (var db = NewDb())
            await new WorkRepository(db).AddAsync(
                new WorkRequest(id, "t", "d", "https://r", "main", "patch"),
                default
            );

        using (var db = NewDb())
        {
            var repo = new WorkRepository(db);
            var w = await repo.GetAsync(id, default);
            Assert.NotNull(w);
            Assert.Equal("https://r", w!.RepoUrl);
            w.MarkRunning();
            await repo.UpdateAsync(w, default);

            var run = AgentRun.Start(id, "claude", "m", "t");
            await repo.AddRunAsync(run, default);
            run.Complete("{\"ok\":true}");
            await repo.UpdateRunAsync(run, default);
        }

        using (var db = NewDb())
        {
            var repo = new WorkRepository(db);
            Assert.Equal(WorkRequestStatus.Running, (await repo.GetAsync(id, default))!.Status);
            var runs = await repo.GetRunsAsync(id, default);
            Assert.Single(runs);
            Assert.Equal(AgentRunStatus.Completed, runs[0].Status);
        }
    }
}
