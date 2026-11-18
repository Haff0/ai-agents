using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Infrastructure.Workspace;
using Hrm.Tests.Workspace;
using Hrm.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Tenancy;

/// <summary>Plan 015 × plan 017: workspace có namespace theo tenant+project vẫn được dọn đúng, và dọn xuyên tenant thấy mọi trạng thái.</summary>
public class WorkspaceNamespaceTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly WorkspaceOptions _options;
    private readonly WorkspaceSweeper _sweeper;

    public WorkspaceNamespaceTests()
    {
        _options = new WorkspaceOptions
        {
            RootPath = _tmp.Sub("root"),
            RetentionHours = 24,
            AllowFileRepos = true,
        };
        _sweeper = new WorkspaceSweeper(
            Options.Create(_options),
            NullLogger<WorkspaceSweeper>.Instance
        );
    }

    public void Dispose() => _tmp.Dispose();

    private string RunDir(string? ns, Guid id) =>
        ns is null
            ? Path.Combine(_tmp.Sub("root"), "runs", id.ToString("N"))
            : Path.Combine(_tmp.Sub("root"), "runs", ns, id.ToString("N"));

    private string MakeRun(string? ns, Guid id, TimeSpan age)
    {
        var dir = RunDir(ns, id);
        Directory.CreateDirectory(Path.Combine(dir, ".ai-run"));
        File.WriteAllText(Path.Combine(dir, "a.txt"), "x");
        var when = DateTime.UtcNow - age;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(f, when);
        foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories))
            Directory.SetLastWriteTimeUtc(d, when);
        Directory.SetLastWriteTimeUtc(dir, when);
        return dir;
    }

    [Fact]
    public async Task Sweeper_CleansRunsInsideTenantProjectNamespaces()
    {
        var ns = TenantNamespaces.WorkspaceSegment(Guid.NewGuid(), Guid.NewGuid())!;
        var expired = Guid.NewGuid();
        var fresh = Guid.NewGuid();
        var active = Guid.NewGuid();
        var plain = Guid.NewGuid();
        MakeRun(ns, expired, TimeSpan.FromHours(48));
        MakeRun(ns, fresh, TimeSpan.FromHours(1));
        MakeRun(ns, active, TimeSpan.FromHours(48));
        MakeRun(null, plain, TimeSpan.FromHours(48));
        var stranger = Path.Combine(
            _tmp.Sub("root"),
            "runs",
            "not-a-namespace",
            Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(stranger);
        Directory.SetLastWriteTimeUtc(stranger, DateTime.UtcNow.AddDays(-9));

        var result = await _sweeper.SweepAsync(
            (id, _) => Task.FromResult(id == active),
            CancellationToken.None
        );

        Assert.False(Directory.Exists(RunDir(ns, expired)));
        Assert.True(Directory.Exists(RunDir(ns, fresh)));
        Assert.True(Directory.Exists(RunDir(ns, active)));
        Assert.False(Directory.Exists(RunDir(null, plain)));
        Assert.True(Directory.Exists(stranger)); // không phải namespace do provisioner tạo: không đụng tới
        Assert.Equal(2, result.Removed);
    }

    [Fact]
    public async Task CleanupService_SeesRunningRequestsOfEveryTenant()
    {
        var dbName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddScoped<IWorkRepository, WorkRepository>();
        services.AddTenancy(new ConfigurationBuilder().Build()); // ITenantContext theo scope: rỗng (fail-closed) mặc định
        using var provider = services.BuildServiceProvider();

        var tenantA = Guid.NewGuid();
        var projectA = Guid.NewGuid();
        var ns = TenantNamespaces.WorkspaceSegment(tenantA, projectA)!;

        Guid running,
            finished;
        using (var scope = provider.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(tenantA, "alice");
            var repo = scope.ServiceProvider.GetRequiredService<IWorkRepository>();
            var w1 = new WorkRequest(Guid.NewGuid(), tenantA, projectA, "t", "d", null, null, null);
            w1.MarkRunning();
            var w2 = new WorkRequest(Guid.NewGuid(), tenantA, projectA, "t", "d", null, null, null);
            w2.MarkRunning();
            w2.MarkCompleted("ok");
            await repo.AddAsync(w1, default);
            await repo.AddAsync(w2, default);
            running = w1.Id;
            finished = w2.Id;
        }
        MakeRun(ns, running, TimeSpan.FromHours(48));
        MakeRun(ns, finished, TimeSpan.FromHours(48));

        var service = new WorkspaceCleanupService(
            _sweeper,
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(_options),
            NullLogger<WorkspaceCleanupService>.Instance
        );
        var result = await service.SweepOnceAsync(CancellationToken.None);

        // Request Running của tenant A không bị coi là "không tồn tại" dù scope dọn dẹp không thuộc tenant nào.
        Assert.True(Directory.Exists(RunDir(ns, running)));
        Assert.False(Directory.Exists(RunDir(ns, finished)));
        Assert.Equal(1, result.Removed);
        Assert.Equal(1, result.SkippedActive);
    }
}
