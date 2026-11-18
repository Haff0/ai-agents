using Hrm.Application;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Diagnostics;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Diagnostics;

internal sealed class DiagnosticsRig : IDisposable
{
    public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "hrm-diagnostics-tests-" + Guid.NewGuid().ToString("N"));
    public RunCaptureContext Context { get; } = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    public ManualTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);
    public RunDiagnosticsOptions Options { get; }
    public ServiceProvider Services { get; }
    public IArtifactStore Store => Services.GetRequiredService<IArtifactStore>();
    public IRunTranscriptWriter Writer => Services.GetRequiredService<IRunTranscriptWriter>();
    public DiagnosticsRig(Action<RunDiagnosticsOptions>? configure = null)
    {
        Options = new() { Enabled = true, RootPath = Path.Combine(DirectoryPath, "evidence"), FlushMilliseconds = 50 };
        configure?.Invoke(Options); Options.Validate();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Messaging:Provider"] = "InMemory", ["ConnectionStrings:Default"] = "Host=unused;Database=unused" }).Build();
        var services = new ServiceCollection(); services.AddLogging(); services.AddSingleton<IConfiguration>(config);
        services.AddInfrastructure(config); services.AddApplication();
        services.RemoveAll<DbContextOptions<AppDbContext>>(); services.RemoveAll<DbContextOptions>();
        var name = Guid.NewGuid().ToString(); services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddSingleton(Options); services.AddSingleton<TimeProvider>(Time);
        Services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }
    public IServiceScope Scope(Guid? tenant = null)
    {
        var scope = Services.CreateScope(); var context = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        if (tenant is { } value) context.SetTenant(value, "diagnostics-test"); else context.SetSystem();
        return scope;
    }
    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> action, Guid? tenant = null)
    {
        using var scope = Scope(tenant); return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
    public async Task SeedAsync()
    {
        await DbAsync(async db =>
        {
            db.Projects.Add(Project.Create(Context.ProjectId, Context.TenantId, "Diagnostics"));
            var work = new WorkRequest(Context.WorkRequestId, Context.TenantId, Context.ProjectId, "Task", "d", null, null, null); work.MarkRunning();
            db.WorkRequests.Add(work);
            var run = AgentRun.Start(Context.WorkRequestId, "fake", "model", "T2", "WP", tenantId: Context.TenantId);
            db.Entry(run).Property(r => r.Id).CurrentValue = Context.RunId;
            db.AgentRuns.Add(run); await db.SaveChangesAsync(); return 0;
        });
    }
    public async Task FinishAsync(bool finishWork = true)
    {
        await DbAsync(async db =>
        {
            (await db.AgentRuns.SingleAsync(r => r.Id == Context.RunId)).Complete("{}");
            if (finishWork) (await db.WorkRequests.SingleAsync(w => w.Id == Context.WorkRequestId)).MarkCompleted("done");
            await db.SaveChangesAsync(); return 0;
        });
    }
    public async Task<string> TextAsync(string name, RunCaptureContext? context = null)
    {
        await using var stream = await Store.OpenAsync(context ?? Context, name, default);
        Assert.NotNull(stream); using var reader = new StreamReader(stream); return await reader.ReadToEndAsync();
    }
    public TranscriptAiCliRunner Wrap(IAiCliRunner runner) => new(runner, Writer, Services.GetRequiredService<IRunArtifactCapture>(),
        Services.GetRequiredService<Hrm.Application.Abstractions.Security.IOutputRedactor>(), Options, NullLogger<TranscriptAiCliRunner>.Instance);
    public void Dispose()
    {
        Services.Dispose();
        try { if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, true); } catch (IOException) { }
    }
}

internal sealed class ScriptedDiagnosticsRunner : IAiCliRunner
{
    public int Calls { get; private set; }
    public Func<AiCliRequest, CancellationToken, Task<AiCliResult>> Behavior { get; set; }
        = (_, _) => Task.FromResult(new AiCliResult(0, "output", "", false, TimeSpan.FromMilliseconds(1), false));
    public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) { Calls++; return Behavior(request, ct); }
}
