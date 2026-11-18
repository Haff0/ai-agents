using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.Common;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Persistence;

public class LifecycleTests
{
    private sealed class FakeBus : IEventOutbox
    {
        public List<IntegrationEvent> Published { get; } = new();

        public void Enqueue<TEvent>(TEvent @event)
            where TEvent : IntegrationEvent => Published.Add(@event);
    }

    private static WorkRepository NewRepo() =>
        new(
            new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseInMemoryDatabase(Guid.NewGuid().ToString())
                    .Options
            )
        );

    [Fact]
    public void CancelStateMachine()
    {
        var q = new WorkRequest(Guid.NewGuid(), "t", "d");
        q.RequestCancel();
        Assert.Equal(WorkRequestStatus.Cancelled, q.Status);

        var r = new WorkRequest(Guid.NewGuid(), "t", "d");
        r.MarkRunning();
        r.RequestCancel();
        Assert.Equal(WorkRequestStatus.Cancelling, r.Status);
        r.MarkCancelled();
        Assert.True(r.IsTerminal);

        var done = new WorkRequest(Guid.NewGuid(), "t", "d");
        done.MarkRunning();
        done.MarkCompleted("ok");
        Assert.Throws<InvalidOperationException>(() => done.RequestCancel());
    }

    [Fact]
    public async Task ListFiltersAndPages()
    {
        var repo = NewRepo();
        for (var i = 0; i < 5; i++)
            await repo.AddAsync(new WorkRequest(Guid.NewGuid(), $"t{i}", "d"), default);
        var running = new WorkRequest(Guid.NewGuid(), "run", "d");
        running.MarkRunning();
        await repo.AddAsync(running, default);

        var h = new ListWorkRequestsHandler(repo);
        var page = await h.HandleAsync(WorkRequestStatus.Queued, 0, 2, default);
        Assert.Equal(5, page.Total);
        Assert.Equal(2, page.Items.Count);
        Assert.Single((await h.HandleAsync(WorkRequestStatus.Running, 0, 10, default)).Items);
    }

    [Fact]
    public async Task CreateIsIdempotent()
    {
        var repo = NewRepo();
        var bus = new FakeBus();
        var h = new CreateWorkRequestHandler(repo, bus);
        var a = await h.HandleAsync(
            new CreateWorkRequestCommand("t", "d", IdempotencyKey: "k1"),
            "c",
            default
        );
        var b = await h.HandleAsync(
            new CreateWorkRequestCommand("t", "d", IdempotencyKey: "k1"),
            "c",
            default
        );
        Assert.Equal(a, b);
        Assert.Single(bus.Published);
        Assert.Single((await repo.ListAsync(null, 0, 10, default)).Items);
    }

    [Fact]
    public async Task CancelAndRetryHandlers()
    {
        var repo = NewRepo();
        var bus = new FakeBus();
        var id = Guid.NewGuid();
        var w = new WorkRequest(id, "t", "d");
        w.MarkRunning();
        await repo.AddAsync(w, default);

        var cancel = new CancelWorkRequestHandler(repo, bus);
        Assert.Equal(
            LifecycleOutcome.NotFound,
            (await cancel.HandleAsync(Guid.NewGuid(), "c", default)).Outcome
        );
        Assert.Equal(LifecycleOutcome.Ok, (await cancel.HandleAsync(id, "c", default)).Outcome);
        Assert.Single(bus.Published);

        var retry = new RetryWorkRequestHandler(repo, bus);
        Assert.Equal(
            LifecycleOutcome.Conflict,
            (await retry.HandleAsync(id, RetryMode.Requeue, "c", default)).Outcome
        );

        w.MarkCancelled();
        await repo.UpdateAsync(w, default);
        var fresh = await retry.HandleAsync(id, RetryMode.NewRequest, "c", default);
        Assert.NotEqual(id, fresh.Id);
        var again = await retry.HandleAsync(id, RetryMode.Requeue, "c", default);
        Assert.Equal(id, again.Id);
        Assert.Equal(WorkRequestStatus.Queued, (await repo.GetAsync(id, default))!.Status);
    }
}
