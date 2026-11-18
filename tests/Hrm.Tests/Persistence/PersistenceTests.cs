using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Persistence;

public class PersistenceTests
{
    private static AppDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options);

    [Fact]
    public void ValidTransitions()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        Assert.Equal(WorkRequestStatus.Queued, w.Status);
        w.MarkRunning();
        w.MarkCompleted("ok");
        Assert.Equal(WorkRequestStatus.Completed, w.Status);
        Assert.Equal("ok", w.Summary);
    }

    [Fact]
    public void FailedCanRequeue()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.MarkRunning();
        w.MarkFailed("boom");
        w.Requeue();
        Assert.Equal(WorkRequestStatus.Queued, w.Status);
    }

    [Fact]
    public void InvalidTransitionsThrow()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        Assert.Throws<InvalidOperationException>(() => w.MarkCompleted("x"));
        Assert.Throws<InvalidOperationException>(() => w.MarkFailed("x"));
        Assert.Throws<InvalidOperationException>(() => w.Requeue());
        w.MarkRunning();
        Assert.Throws<InvalidOperationException>(() => w.MarkRunning());
        w.MarkCompleted("x");
        Assert.Throws<InvalidOperationException>(() => w.Requeue());
    }

    [Fact]
    public void AgentRunLifecycle()
    {
        var r = AgentRun.Start(Guid.NewGuid(), "claude", "m", "tier1", "p1", "manual");
        Assert.Equal(AgentRunStatus.Running, r.Status);
        r.Complete("{}");
        Assert.NotNull(r.EndedUtc);
        Assert.Throws<InvalidOperationException>(() => r.Fail("x"));
    }

    [Fact]
    public async Task RepositoryRoundTrip()
    {
        var name = Guid.NewGuid().ToString();
        var id = Guid.NewGuid();
        using (var db = NewDb(name))
        {
            var repo = new WorkRepository(db);
            await repo.AddAsync(
                new WorkRequest(id, "t", "d", "https://r", "main", "patch"),
                default
            );
        }
        using (var db = NewDb(name))
        {
            var repo = new WorkRepository(db);
            var w = await repo.GetAsync(id, default);
            Assert.NotNull(w);
            Assert.Equal("https://r", w!.RepoUrl);
            w.SetPullRequest("https://github.com/acme/repo/pull/42", 42, "open");
            await repo.UpdateAsync(w, default);

            var run = AgentRun.Start(id, "claude", "m", "t");
            await repo.AddRunAsync(run, default);
            run.Complete("{\"ok\":true}");
            await repo.UpdateRunAsync(run, default);
        }
        using (var db = NewDb(name))
        {
            var repo = new WorkRepository(db);
            var w = await repo.GetAsync(id, default);
            Assert.Equal(WorkRequestStatus.Queued, w!.Status);
            Assert.Equal("https://github.com/acme/repo/pull/42", w.PullRequestUrl);
            Assert.Equal(42, w.PullRequestNumber);
            Assert.Equal("open", w.PullRequestState);
            var runs = await repo.GetRunsAsync(id, default);
            Assert.Single(runs);
            Assert.Equal(AgentRunStatus.Completed, runs[0].Status);
            Assert.Equal("{\"ok\":true}", runs[0].ResultJson);
        }
    }

    [Fact]
    public void PullRequestMetadataLifecycle()
    {
        var w = new WorkRequest(Guid.NewGuid(), "t", "d");
        w.SetPullRequest("https://github.com/acme/repo/pull/7", 7, "open");
        Assert.Equal("https://github.com/acme/repo/pull/7", w.PullRequestUrl);
        Assert.Equal(7, w.PullRequestNumber);
        Assert.Equal("open", w.PullRequestState);

        w.UpdatePullRequestState("merged");
        Assert.Equal("merged", w.PullRequestState);

        w.ClearPullRequest();
        Assert.Null(w.PullRequestUrl);
        Assert.Null(w.PullRequestNumber);
        Assert.Null(w.PullRequestState);
    }

    [Fact]
    public async Task GetHandlerReturnsDtos()
    {
        using var db = NewDb(Guid.NewGuid().ToString());
        var repo = new WorkRepository(db);
        var id = Guid.NewGuid();
        await repo.AddAsync(new WorkRequest(id, "title", "d"), default);
        await repo.AddRunAsync(AgentRun.Start(id, "claude", "m", "t"), default);

        var h = new GetWorkRequestHandler(repo);
        var dto = await h.HandleAsync(id, default);
        Assert.Equal("title", dto!.Title);
        var res = await h.HandleResultAsync(id, default);
        Assert.Single(res!.Runs);
        Assert.Null(await h.HandleAsync(Guid.NewGuid(), default));
        Assert.Null(await h.HandleResultAsync(Guid.NewGuid(), default));
    }
}
