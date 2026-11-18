using ConnectAI.Abstractions;
using Hrm.Application;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Dispatch;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Preview;

internal sealed class PreviewRig : IDisposable
{
    public Guid TenantId { get; } = Guid.NewGuid();
    public Guid ProjectId { get; } = Guid.NewGuid();
    public ManualTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);
    public RecordingPreviewModel Model { get; } = new();
    public BombExecution Bomb { get; } = new();
    public ServiceProvider Services { get; }

    public PreviewRig()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Messaging:Provider"] = "InMemory",
                    ["ConnectionStrings:Default"] = "Host=unused;Database=unused",
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddInfrastructure(config);
        services.AddApplication();
        services.AddDispatch(config);
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.RemoveAll<DbContextOptions>();
        var name = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton<IAiConnectionFactory>(Model);
        services.AddSingleton<IAiCliRunner>(Bomb);
        services.AddSingleton<IWorkspaceProvisioner>(Bomb);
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
        db.Projects.Add(Project.Create(ProjectId, TenantId, "Preview", defaultBranch: "main"));
        db.ProjectMembers.Add(
            ProjectMember.Create(ProjectId, TenantId, "owner", ProjectRole.Owner)
        );
        db.ProjectMembers.Add(
            ProjectMember.Create(ProjectId, TenantId, "other-owner", ProjectRole.Owner)
        );
        await db.SaveChangesAsync();
    }

    public CreateWorkRequestCommand Request(string title = "Task") =>
        new(title, "Implement missing input validation", ProjectId: ProjectId);

    public async Task<Hrm.Contracts.WorkRequests.PlanPreviewResult> Preview(
        CreateWorkRequestCommand? request = null,
        string actor = "owner"
    )
    {
        using var scope = Scope(actor);
        return await scope
            .ServiceProvider.GetRequiredService<IPlanPreviewService>()
            .PreviewAsync(request ?? Request(), default);
    }

    public void EnableModel()
    {
        Services.GetRequiredService<IOptions<PreviewOptions>>().Value.PlannerConnection = "preview";
        Services.GetRequiredService<IOptions<AiConnectionsOptions>>().Value.Connections["preview"] =
            new()
            {
                Kind = AiConnectionKind.Http,
                Provider = "anthropic",
                Model = "claude-haiku-5-5",
            };
    }

    public void Dispose() => Services.Dispose();
}

internal sealed class RecordingPreviewModel : IAiConnectionFactory, ITextGenerationClient
{
    public List<AiTextRequest> Calls { get; } = new();
    public Func<AiTextRequest, CancellationToken, Task<AiTextResult>> Behavior { get; set; } =
        (r, _) =>
            Task.FromResult(
                new AiTextResult("1. Inspect.\n2. Implement.\n3. Verify.", new(30, 20), r.Model)
            );

    public ITextGenerationClient Get(string name) => this;

    public Task<AiTextResult> GenerateAsync(AiTextRequest request, CancellationToken ct)
    {
        lock (Calls)
            Calls.Add(request);
        return Behavior(request, ct);
    }
}

internal sealed class BombExecution : IAiCliRunner, IWorkspaceProvisioner
{
    public int Calls;

    public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
    {
        Calls++;
        throw new InvalidOperationException("Preview attempted execution.");
    }

    public Task<Hrm.Application.Abstractions.Workspace.Workspace> ProvisionAsync(
        WorkspaceRequest request,
        CancellationToken ct
    )
    {
        Calls++;
        throw new InvalidOperationException("Preview attempted workspace.");
    }

    public Task CleanupAsync(
        Hrm.Application.Abstractions.Workspace.Workspace workspace,
        CancellationToken ct
    )
    {
        Calls++;
        throw new InvalidOperationException("Preview attempted cleanup.");
    }
}
