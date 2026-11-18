using Hrm.Application;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Schedules;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Schedules;
using Hrm.Domain.Schedules;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Messaging;
using Hrm.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Schedules;

internal sealed class ScheduleRig : IDisposable
{
    public Guid TenantId { get; } = Guid.NewGuid();
    public Guid ProjectId { get; } = Guid.NewGuid();
    public ManualTimeProvider Time { get; } =
        new(new DateTimeOffset(2026, 10, 18, 12, 0, 0, TimeSpan.Zero));
    public ScheduleHost Host { get; } = new();
    public ServiceProvider Services { get; }

    public ScheduleHostedService Worker() =>
        new(
            Services.GetRequiredService<IServiceScopeFactory>(),
            Time,
            NullLogger<ScheduleHostedService>.Instance
        );

    public ScheduleRig(IReadOnlyDictionary<string, string?>? extraConfig = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Messaging:Provider"] = "InMemory",
            ["ConnectionStrings:Default"] = "Host=unused;Database=unused",
            ["Cost:FallbackEstimateUsd"] = "1",
            ["Cost:CountEstimateWhenCostUnknown"] = "false",
        };
        foreach (var (key, value) in extraConfig ?? new Dictionary<string, string?>())
            settings[key] = value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddInfrastructure(config);
        services.AddApplication();
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.RemoveAll<DbContextOptions>();
        var name = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton<IProjectGitHostResolver>(Host);
        services.AddSingleton<IAiCliRunner>(new BombRunner());
        Services = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true }
        );
    }

    public IServiceScope Scope(string actor = "owner", Guid? tenant = null)
    {
        var scope = Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(tenant ?? TenantId, actor);
        return scope;
    }

    public async Task Seed()
    {
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var project = Project.Create(
            ProjectId,
            TenantId,
            "Schedules",
            "https://github.com/example/repository",
            "main"
        );
        project.ReplaceSettings(
            "{\"schemaVersion\":1,\"git\":{\"provider\":\"github\",\"openPullRequest\":true}}"
        );
        db.Projects.Add(project);
        db.ProjectMembers.Add(
            ProjectMember.Create(ProjectId, TenantId, "owner", ProjectRole.Owner)
        );
        await db.SaveChangesAsync();
    }

    public async Task<Schedule> Create(
        decimal perRun = 2,
        decimal perMonth = 10,
        bool enabled = true
    )
    {
        using var scope = Scope();
        return await scope
            .ServiceProvider.GetRequiredService<ScheduleManagement>()
            .CreateAsync(
                new(
                    ProjectId,
                    "Maintenance",
                    "* * * * *",
                    "UTC",
                    null,
                    null,
                    null,
                    enabled,
                    perRun,
                    perMonth,
                    TemplateId: "nuget-patch-minor"
                ),
                default
            );
    }

    public async Task<ScheduleRun> Fire(Guid schedule, string key)
    {
        using var scope = Scope();
        return await scope
            .ServiceProvider.GetRequiredService<ScheduleManagement>()
            .RunNowAsync(schedule, key, "test", default);
    }

    public async Task SetStatus(
        Guid request,
        bool failed = false,
        bool approval = false,
        bool pr = false
    )
    {
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var w = await db.WorkRequests.SingleAsync(w => w.Id == request);
        w.MarkRunning();
        if (approval)
            w.AwaitApproval();
        else if (failed)
            w.MarkFailed("test failure");
        else
            w.MarkCompleted("done");
        if (pr)
            w.SetPullRequest("https://github.com/example/repository/pull/1", 1, "open");
        await db.SaveChangesAsync();
    }

    public async Task<Schedule> Load(Guid id)
    {
        using var scope = Scope();
        return (
            await scope.ServiceProvider.GetRequiredService<IScheduleStore>().GetAsync(id, default)
        )!;
    }

    public void Dispose() => Services.Dispose();

    private sealed class BombRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct = default) =>
            throw new InvalidOperationException("Test must never execute a real provider.");
    }
}

internal sealed class ScheduleHost : IProjectGitHostResolver, IGitHost
{
    public string State { get; set; } = "open";
    public bool Fail { get; set; }
    public int Reads { get; private set; }

    public IGitHost Resolve(string? provider) => this;

    public Task<string> GetPullRequestStateAsync(
        string repositoryUrl,
        int number,
        CancellationToken ct
    )
    {
        Reads++;
        if (Fail)
            throw new IOException("provider unavailable");
        return Task.FromResult(State);
    }

    public Task<PullRequestInfo> PublishAsync(GitPublishRequest request, CancellationToken ct) =>
        throw new InvalidOperationException("Unexpected publish");

    public Task AddCommentAsync(
        string repositoryUrl,
        int number,
        string comment,
        CancellationToken ct
    ) => throw new InvalidOperationException("Unexpected comment");
}
