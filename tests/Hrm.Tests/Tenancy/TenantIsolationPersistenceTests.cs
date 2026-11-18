using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.Common;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Tenancy;

/// <summary>Cô lập dữ liệu ở tầng persistence/handler: tenant A không đọc, sửa, huỷ được dữ liệu của tenant B.</summary>
public class TenantIsolationPersistenceTests
{
    private static readonly Guid TenantA = Guid.NewGuid();
    private static readonly Guid TenantB = Guid.NewGuid();

    /// <summary>Outbox giả (plan 013): handler không publish trực tiếp nữa mà đưa sự kiện vào Outbox.</summary>
    private sealed class FakeBus : Hrm.Application.Abstractions.Messaging.IEventOutbox
    {
        public List<IntegrationEvent> Published { get; } = new();

        public void Enqueue<TEvent>(TEvent @event)
            where TEvent : IntegrationEvent => Published.Add(@event);
    }

    /// <summary>Một DB dùng chung; mỗi tenant có context + repository riêng như hai request API khác nhau.</summary>
    private sealed class World
    {
        public string Name { get; } = Guid.NewGuid().ToString();

        public (AppDbContext Db, WorkRepository Repo, AmbientTenantContext Ctx) For(
            Guid? tenantId,
            bool system = false
        )
        {
            var ctx = new AmbientTenantContext();
            if (system)
                ctx.SetSystem();
            else if (tenantId is { } t)
                ctx.SetTenant(t, "tester");
            var db = TenancyPersistenceTests.NewDb(Name, ctx);
            return (db, new WorkRepository(db), ctx);
        }
    }

    private static async Task<Guid> SeedAsync(
        World w,
        Guid tenant,
        string title = "t",
        string? key = null
    )
    {
        var (db, repo, _) = w.For(tenant);
        using (db)
        {
            var id = Guid.NewGuid();
            await repo.AddAsync(
                new WorkRequest(
                    id,
                    tenant,
                    DefaultIds.ProjectIdFor(tenant),
                    title,
                    "d",
                    null,
                    null,
                    null,
                    key
                ),
                default
            );
            return id;
        }
    }

    [Fact]
    public async Task TenantCannotReadOtherTenantsWorkRequests()
    {
        var w = new World();
        var idB = await SeedAsync(w, TenantB, "secret-b");
        var idA = await SeedAsync(w, TenantA, "mine");

        var (db, repo, _) = w.For(TenantA);
        using (db)
        {
            Assert.Null(await repo.GetAsync(idB, default));
            Assert.Null(await repo.GetStatusAsync(idB, default));
            Assert.NotNull(await repo.GetAsync(idA, default));

            var (items, total) = await repo.ListAsync(null, 0, 50, default);
            Assert.Equal(1, total);
            Assert.Equal(idA, Assert.Single(items).Id);
        }
    }

    [Fact]
    public async Task IdempotencyKeyDoesNotCrossTenants()
    {
        var w = new World();
        var idB = await SeedAsync(w, TenantB, key: "same-key");

        var (db, repo, ctx) = w.For(TenantA);
        using (db)
        {
            Assert.Null(await repo.GetByIdempotencyKeyAsync("same-key", default));

            var projects = new ProjectRepository(
                db,
                ctx,
                new TenantProvisioner(db, new TenantProvisioningCache())
            );
            var create = new CreateWorkRequestHandler(repo, new FakeBus(), ctx, projects);
            var cmd = new CreateWorkRequestCommand("t", "d", IdempotencyKey: "same-key");
            var idA = await create.HandleAsync(cmd, "c", default);
            Assert.NotEqual(idB, idA);
            Assert.Equal(idA, await create.HandleAsync(cmd, "c", default));
        }

        // Trong phạm vi tenant B, cùng key vẫn trả về request của B.
        var (dbB, repoB, ctxB) = w.For(TenantB);
        using (dbB)
        {
            var projectsB = new ProjectRepository(
                dbB,
                ctxB,
                new TenantProvisioner(dbB, new TenantProvisioningCache())
            );
            var createB = new CreateWorkRequestHandler(repoB, new FakeBus(), ctxB, projectsB);
            Assert.Equal(
                idB,
                await createB.HandleAsync(
                    new CreateWorkRequestCommand("t", "d", IdempotencyKey: "same-key"),
                    "c",
                    default
                )
            );
        }
    }

    [Fact]
    public async Task HandlersTreatOtherTenantsIdAsNotFound()
    {
        var w = new World();
        var idB = await SeedAsync(w, TenantB);

        var (db, repo, _) = w.For(TenantA);
        using (db)
        {
            var bus = new FakeBus();
            Assert.Null(await new GetWorkRequestHandler(repo).HandleAsync(idB, default));
            Assert.Null(await new GetWorkRequestHandler(repo).HandleResultAsync(idB, default));
            Assert.Equal(
                LifecycleOutcome.NotFound,
                (
                    await new CancelWorkRequestHandler(repo, bus).HandleAsync(idB, "c", default)
                ).Outcome
            );
            Assert.Equal(
                LifecycleOutcome.NotFound,
                (
                    await new RetryWorkRequestHandler(repo, bus).HandleAsync(
                        idB,
                        RetryMode.Requeue,
                        "c",
                        default
                    )
                ).Outcome
            );
            Assert.Equal(
                LifecycleOutcome.NotFound,
                (
                    await new RetryWorkRequestHandler(repo, bus).HandleAsync(
                        idB,
                        RetryMode.NewRequest,
                        "c",
                        default
                    )
                ).Outcome
            );
            Assert.Empty(bus.Published);
        }

        // Dữ liệu của B nguyên vẹn sau mọi thử nghiệm của A.
        var (dbB, repoB, _) = w.For(TenantB);
        using (dbB)
            Assert.Equal(WorkRequestStatus.Queued, (await repoB.GetAsync(idB, default))!.Status);
    }

    [Fact]
    public async Task AgentRunsAreFilteredByTenant()
    {
        var w = new World();
        var idB = await SeedAsync(w, TenantB);
        var (dbB, repoB, _) = w.For(TenantB);
        using (dbB)
            await repoB.AddRunAsync(
                AgentRun.Start(idB, "claude", "m", "T2", tenantId: TenantB),
                default
            );

        var (dbA, repoA, _) = w.For(TenantA);
        using (dbA)
        {
            Assert.Empty(await repoA.GetRunsAsync(idB, default));
            Assert.Empty(await dbA.AgentRuns.ToListAsync());
        }

        var (dbB2, repoB2, _) = w.For(TenantB);
        using (dbB2)
            Assert.Single(await repoB2.GetRunsAsync(idB, default));
    }

    [Fact]
    public async Task WritingAnotherTenantsEntityIsRejected()
    {
        var w = new World();
        var idB = await SeedAsync(w, TenantB);

        var (db, repo, _) = w.For(TenantA);
        using (db)
        {
            // Thêm bản ghi mang TenantId khác context.
            await Assert.ThrowsAsync<TenantIsolationException>(() =>
                repo.AddAsync(
                    new WorkRequest(
                        Guid.NewGuid(),
                        TenantB,
                        DefaultIds.ProjectIdFor(TenantB),
                        "t",
                        "d",
                        null,
                        null,
                        null
                    ),
                    default
                )
            );
        }

        // Sửa thực thể của B bằng cách gắn thẳng vào context A (đường vòng qua filter đọc).
        WorkRequest foreign;
        var (dbB, repoB, _) = w.For(TenantB);
        using (dbB)
            foreign = (await repoB.GetAsync(idB, default))!;
        foreign.MarkRunning();
        var (dbA2, repoA2, _) = w.For(TenantA);
        using (dbA2)
            await Assert.ThrowsAsync<TenantIsolationException>(() =>
                repoA2.UpdateAsync(foreign, default)
            );

        var (dbB2, repoB2, _) = w.For(TenantB);
        using (dbB2)
            Assert.Equal(WorkRequestStatus.Queued, (await repoB2.GetAsync(idB, default))!.Status);
    }

    [Fact]
    public async Task TenantIdOfExistingRowCannotBeChanged()
    {
        var w = new World();
        var id = await SeedAsync(w, TenantA);

        var (db, repo, _) = w.For(TenantA);
        using (db)
        {
            var entity = (await repo.GetAsync(id, default))!;
            typeof(WorkRequest)
                .GetProperty(nameof(WorkRequest.TenantId))!
                .SetValue(entity, TenantB);
            await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task ContextWithoutTenantIsFailClosed()
    {
        var w = new World();
        await SeedAsync(w, TenantA);

        var (db, repo, _) = w.For(null);
        using (db)
        {
            Assert.Empty((await repo.ListAsync(null, 0, 50, default)).Items);
            Assert.Empty(await db.Projects.ToListAsync());
            Assert.Empty(await db.Tenants.ToListAsync());
            await Assert.ThrowsAsync<TenantIsolationException>(() =>
                repo.AddAsync(new WorkRequest(Guid.NewGuid(), "t", "d"), default)
            );
        }
    }

    [Fact]
    public async Task SystemContextSeesEveryTenant()
    {
        var w = new World();
        await SeedAsync(w, TenantA);
        await SeedAsync(w, TenantB);

        var (db, repo, _) = w.For(null, system: true);
        using (db)
            Assert.Equal(2, (await repo.ListAsync(null, 0, 50, default)).Total);
    }

    [Fact]
    public async Task ProjectsMembersAndTenantsAreIsolated()
    {
        var w = new World();
        foreach (var t in new[] { TenantA, TenantB })
        {
            var ctx = new AmbientTenantContext();
            ctx.SetTenant(t, "tester");
            using var db = TenancyPersistenceTests.NewDb(w.Name, ctx);
            db.Tenants.Add(Tenant.Create(t, "T-" + t.ToString("N")[..4]));
            var p = Project.Create(Guid.NewGuid(), t, "P", isDefault: true);
            db.Projects.Add(p);
            db.ProjectMembers.Add(ProjectMember.Create(p.Id, t, "alice", ProjectRole.Owner));
            await db.SaveChangesAsync();
        }

        var ctxA = new AmbientTenantContext();
        ctxA.SetTenant(TenantA, "tester");
        using var dbA = TenancyPersistenceTests.NewDb(w.Name, ctxA);
        Assert.Equal(TenantA, Assert.Single(await dbA.Projects.ToListAsync()).TenantId);
        Assert.Equal(TenantA, Assert.Single(await dbA.ProjectMembers.ToListAsync()).TenantId);
        Assert.Equal(TenantA, Assert.Single(await dbA.Tenants.ToListAsync()).Id);

        // Ghi project cho tenant khác bị chặn.
        dbA.Projects.Add(Project.Create(Guid.NewGuid(), TenantB, "evil"));
        await Assert.ThrowsAsync<TenantIsolationException>(() => dbA.SaveChangesAsync());
    }

    [Fact]
    public async Task WorkerContextFromMessageScopesTheRun()
    {
        var w = new World();
        var idB = await SeedAsync(w, TenantB);

        // Message mang TenantId sai (A) cho request của B: handler không thấy request → không chạy gì.
        var (db, repo, ctx) = w.For(null);
        using (db)
        {
            ctx.UseMessageTenant(TenantA);
            var executed = false;
            var status = await new RunWorkRequestHandler(
                repo,
                new RunCancellationRegistry()
            ).HandleAsync(
                idB,
                (_, _) =>
                {
                    executed = true;
                    return Task.CompletedTask;
                },
                CancellationToken.None
            );
            Assert.Null(status);
            Assert.False(executed);
        }

        // Đúng tenant thì chạy.
        var (db2, repo2, ctx2) = w.For(null);
        using (db2)
        {
            ctx2.UseMessageTenant(TenantB);
            var status = await new RunWorkRequestHandler(
                repo2,
                new RunCancellationRegistry()
            ).HandleAsync(idB, (_, _) => Task.CompletedTask, CancellationToken.None);
            Assert.Equal(WorkRequestStatus.Completed, status);
        }

        // Message cũ chưa có TenantId (Empty) → chế độ hệ thống, vẫn xử lý được.
        var idB2 = await SeedAsync(w, TenantB);
        var (db3, repo3, ctx3) = w.For(null);
        using (db3)
        {
            ctx3.UseMessageTenant(Guid.Empty);
            Assert.True(ctx3.IsSystem);
            var status = await new RunWorkRequestHandler(
                repo3,
                new RunCancellationRegistry()
            ).HandleAsync(idB2, (_, _) => Task.CompletedTask, CancellationToken.None);
            Assert.Equal(WorkRequestStatus.Completed, status);
        }
    }

    [Fact]
    public async Task CreateHandlerStampsTenantAndProjectAndPublishesThem()
    {
        var w = new World();
        var ctx = new AmbientTenantContext();
        ctx.SetTenant(TenantA, "alice");
        using var db = TenancyPersistenceTests.NewDb(w.Name, ctx);
        var projects = new ProjectRepository(
            db,
            ctx,
            new TenantProvisioner(db, new TenantProvisioningCache())
        );
        var repo = new WorkRepository(db);
        var bus = new FakeBus();
        var handler = new CreateWorkRequestHandler(repo, bus, ctx, projects);

        var id = await handler.HandleAsync(new CreateWorkRequestCommand("t", "d"), "c", default);

        var stored = (await repo.GetAsync(id, default))!;
        Assert.Equal(TenantA, stored.TenantId);
        Assert.Equal(DefaultIds.ProjectIdFor(TenantA), stored.ProjectId);
        var evt = Assert.IsType<Hrm.Contracts.Events.WorkRequestCreatedEvent>(
            Assert.Single(bus.Published)
        );
        Assert.Equal(TenantA, evt.TenantId);
        Assert.Equal(stored.ProjectId, evt.ProjectId);

        // Project của tenant khác → không tồn tại.
        await Assert.ThrowsAsync<ProjectNotFoundException>(() =>
            handler.HandleAsync(
                new CreateWorkRequestCommand("t", "d", ProjectId: Guid.NewGuid()),
                "c",
                default
            )
        );
    }

    [Fact]
    public async Task CancelAndRetryEventsCarryTenant()
    {
        var w = new World();
        var id = await SeedAsync(w, TenantA);
        var (db, repo, _) = w.For(TenantA);
        using (db)
        {
            var bus = new FakeBus();
            var run = await repo.GetAsync(id, default);
            run!.MarkRunning();
            await repo.UpdateAsync(run, default);
            await new CancelWorkRequestHandler(repo, bus).HandleAsync(id, "c", default);
            var cancel = Assert.IsType<Hrm.Contracts.Events.WorkRequestCancelRequestedEvent>(
                Assert.Single(bus.Published)
            );
            Assert.Equal(TenantA, cancel.TenantId);

            run = await repo.GetAsync(id, default);
            run!.MarkCancelled();
            await repo.UpdateAsync(run, default);
            var retry = await new RetryWorkRequestHandler(repo, bus).HandleAsync(
                id,
                RetryMode.NewRequest,
                "c",
                default
            );
            var created = Assert.IsType<Hrm.Contracts.Events.WorkRequestCreatedEvent>(
                bus.Published.Last()
            );
            Assert.Equal(TenantA, created.TenantId);
            Assert.Equal(DefaultIds.ProjectIdFor(TenantA), created.ProjectId);
            var copy = await repo.GetAsync(retry.Id!.Value, default);
            Assert.Equal(TenantA, copy!.TenantId);
            Assert.Equal(DefaultIds.ProjectIdFor(TenantA), copy.ProjectId);
        }
    }
}
