using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Workspace;
using Hrm.Tests.Messaging;
using Hrm.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Workspace;

[Collection("WorkspaceLifecycle")]
public sealed class WorkspaceJanitorTests
{
    [Theory]
    [InlineData(WorkRequestStatus.Queued, true)]
    [InlineData(WorkRequestStatus.Running, true)]
    [InlineData(WorkRequestStatus.AwaitingApproval, true)]
    [InlineData(WorkRequestStatus.Cancelling, true)]
    [InlineData(WorkRequestStatus.Completed, false)]
    [InlineData(WorkRequestStatus.Failed, false)]
    [InlineData(WorkRequestStatus.Cancelled, false)]
    public async Task JanitorUsesAllTenantActivityAndGraceAndIsIdempotent(
        WorkRequestStatus status,
        bool keep
    )
    {
        using var rig = new Rig();
        var work = new WorkRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Task",
            "Description",
            null,
            null,
            null
        );
        switch (status)
        {
            case WorkRequestStatus.Running:
                work.MarkRunning();
                break;
            case WorkRequestStatus.AwaitingApproval:
                work.MarkRunning();
                work.AwaitApproval();
                break;
            case WorkRequestStatus.Cancelling:
                work.MarkRunning();
                work.RequestCancel();
                break;
            case WorkRequestStatus.Completed:
                work.MarkRunning();
                work.MarkCompleted("done");
                break;
            case WorkRequestStatus.Failed:
                work.MarkRunning();
                work.MarkFailed("failure");
                break;
            case WorkRequestStatus.Cancelled:
                work.RequestCancel();
                break;
        }
        using (var scope = rig.SystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.WorkRequests.Add(work);
            await db.SaveChangesAsync();
        }
        var path = rig.MakeRun(work.Id, old: true);
        var fresh = rig.MakeRun(Guid.NewGuid(), old: false);
        var result = await rig.Janitor.SweepOnceAsync(default);
        Assert.Equal(keep, Directory.Exists(path));
        Assert.True(Directory.Exists(fresh));
        Assert.Equal(keep ? 0 : 1, result.Removed);
        Assert.Equal(0, (await rig.Janitor.SweepOnceAsync(default)).Removed);
    }

    [Fact]
    public async Task LeaseReaperTerminalStateReleasesCrashedAgentRunDirectory()
    {
        using var rig = new Rig();
        var work = new WorkRequest(Guid.NewGuid(), "Task", "Description");
        work.MarkRunning("dead-worker", rig.Time.GetUtcNow().UtcDateTime.AddHours(-1));
        using (var scope = rig.SystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.WorkRequests.Add(work);
            db.AgentRuns.Add(AgentRun.Start(work.Id, "fake", "model", "T1"));
            await db.SaveChangesAsync();
        }
        var path = rig.MakeRun(work.Id, old: true);
        Assert.Equal(0, (await rig.Janitor.SweepOnceAsync(default)).Removed);
        using (var scope = rig.SystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var current = await db.WorkRequests.SingleAsync();
            Assert.Equal(
                LeaseExpiryOutcome.Failed,
                current.ExpireLease(rig.Time.GetUtcNow().UtcDateTime, 1)
            );
            await db.SaveChangesAsync();
        }
        Assert.Equal(1, (await rig.Janitor.SweepOnceAsync(default)).Removed);
        Assert.False(Directory.Exists(path));
    }

    private sealed class Rig : IDisposable
    {
        private readonly TempDir temp = new();
        public ManualTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);
        private readonly ServiceProvider services;
        public WorkspaceJanitor Janitor { get; }

        public Rig()
        {
            var options = Options.Create(new WorkspaceOptions { RootPath = temp.Sub("root") });
            var collection = new ServiceCollection();
            collection.AddScoped<ITenantContextAccessor, AmbientTenantContext>();
            collection.AddScoped<ITenantContext>(sp =>
                sp.GetRequiredService<ITenantContextAccessor>()
            );
            var name = Guid.NewGuid().ToString();
            collection.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name));
            collection.AddScoped<IWorkspaceActivity, WorkspaceActivity>();
            collection.AddSingleton<TimeProvider>(Time);
            services = collection.BuildServiceProvider(
                new ServiceProviderOptions { ValidateScopes = true }
            );
            Janitor = new(
                new WorkspaceSweeper(options, NullLogger<WorkspaceSweeper>.Instance),
                new WorkspaceQuota(options, Time),
                services.GetRequiredService<IServiceScopeFactory>(),
                options,
                Time,
                NullLogger<WorkspaceJanitor>.Instance
            );
        }

        public IServiceScope SystemScope()
        {
            var scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
            return scope;
        }

        public string MakeRun(Guid id, bool old)
        {
            var path = temp.Sub(Path.Combine("root", "runs", id.ToString("N")));
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "file"), "data");
            if (old)
            {
                File.SetLastWriteTimeUtc(Path.Combine(path, "file"), DateTime.UtcNow.AddDays(-2));
                Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
            }
            return path;
        }

        public void Dispose()
        {
            services.Dispose();
            temp.Dispose();
        }
    }
}
