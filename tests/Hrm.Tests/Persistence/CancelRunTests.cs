using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Persistence;

public class CancelRunTests
{
    private static WorkRepository NewRepo() =>
        new(
            new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseInMemoryDatabase(Guid.NewGuid().ToString())
                    .Options
            )
        );

    private static async Task<(WorkRepository repo, Guid id)> SeedAsync()
    {
        var repo = NewRepo();
        var id = Guid.NewGuid();
        await repo.AddAsync(new WorkRequest(id, "t", "d"), CancellationToken.None);
        return (repo, id);
    }

    [Fact]
    public async Task Cancel_event_stops_running_work_and_marks_cancelled()
    {
        var (repo, id) = await SeedAsync();
        var registry = new RunCancellationRegistry();
        var run = new RunWorkRequestHandler(repo, registry);
        var cancel = new HandleCancelRequestedHandler(registry, repo);
        var started = new TaskCompletionSource();
        var observedCancel = false;

        var task = run.HandleAsync(
            id,
            async (_, token) =>
            {
                started.SetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                    observedCancel = true;
                    throw;
                }
            },
            CancellationToken.None
        );

        await started.Task;
        var w = await repo.GetAsync(id, CancellationToken.None);
        w!.RequestCancel();
        await repo.UpdateAsync(w, CancellationToken.None);
        await cancel.HandleAsync(id, CancellationToken.None);

        Assert.Equal(WorkRequestStatus.Cancelled, await task);
        Assert.True(observedCancel);
        Assert.False(registry.IsRunning(id));
    }

    [Fact]
    public async Task Successful_and_failed_runs_reach_terminal_status()
    {
        var (repo, id) = await SeedAsync();
        var run = new RunWorkRequestHandler(repo, new RunCancellationRegistry());
        Assert.Equal(
            WorkRequestStatus.Completed,
            await run.HandleAsync(id, (_, _) => Task.CompletedTask, CancellationToken.None)
        );

        var (repo2, id2) = await SeedAsync();
        var run2 = new RunWorkRequestHandler(repo2, new RunCancellationRegistry());
        Assert.Equal(
            WorkRequestStatus.Failed,
            await run2.HandleAsync(
                id2,
                (_, _) => throw new InvalidOperationException("boom"),
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task Already_cancelled_request_is_not_executed()
    {
        var (repo, id) = await SeedAsync();
        var w = await repo.GetAsync(id, CancellationToken.None);
        w!.RequestCancel();
        await repo.UpdateAsync(w, CancellationToken.None);
        var executed = false;
        var run = new RunWorkRequestHandler(repo, new RunCancellationRegistry());

        var status = await run.HandleAsync(
            id,
            (_, _) =>
            {
                executed = true;
                return Task.CompletedTask;
            },
            CancellationToken.None
        );

        Assert.Equal(WorkRequestStatus.Cancelled, status);
        Assert.False(executed);
    }

    [Fact]
    public async Task Cancel_without_local_run_finalizes_cancelling()
    {
        var (repo, id) = await SeedAsync();
        var w = await repo.GetAsync(id, CancellationToken.None);
        w!.MarkRunning();
        w.RequestCancel();
        await repo.UpdateAsync(w, CancellationToken.None);

        await new HandleCancelRequestedHandler(new RunCancellationRegistry(), repo).HandleAsync(
            id,
            CancellationToken.None
        );

        Assert.Equal(
            WorkRequestStatus.Cancelled,
            (await repo.GetAsync(id, CancellationToken.None))!.Status
        );
    }
}
