using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Application;
using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Issues;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Messaging;
using Hrm.Tests.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Tests.Issues;

internal static class IssueSamples
{
    public static readonly Guid Tenant = Guid.NewGuid();
    public static readonly Guid Project = Guid.NewGuid();
    public const string Secret = "a-webhook-secret-with-more-than-32-characters";
    public static IntakePolicy Policy() => new()
    {
        Enabled = true,
        Connections = [new() { System = "github", Id = "default", WebhookSecret = Secret, ApiToken = "fake-pat",
            Bindings = [new() { Resource = "org/repo", TenantId = Tenant, ProjectId = Project, AllowedActors = ["maintainer"] }] },
            new() { System = "jira", Id = "team", WebhookSecret = Secret, ApiToken = "fake-jira", Email = "bot@example.com", SiteUrl = "https://example.atlassian.net",
            Bindings = [new() { Resource = "TEAM", TenantId = Tenant, ProjectId = Project, AllowedActors = ["account-1"] }] }]
    };
    public static JsonObject GitHub() => JsonNode.Parse("""
        {"action":"labeled","repository":{"full_name":"org/repo"},"sender":{"login":"maintainer"},"label":{"name":"ai-task"},
        "issue":{"number":17,"state":"open","title":"Implement safe task","body":"Untrusted acceptance text","labels":[{"name":"ai-task"}]},
        "comment":{"body":"/ai run","user":{"login":"maintainer"}}}
        """)!.AsObject();
    public static JsonObject Jira() => JsonNode.Parse("""
        {"webhookEvent":"jira:issue_updated","user":{"accountId":"account-1"},"issue":{"key":"TEAM-17","fields":{
        "project":{"key":"TEAM"},"summary":"Implement safe task","description":{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"Acceptance"}]}]},"labels":["ai-task"]}},
        "changelog":{"items":[{"field":"labels","fromString":"other","toString":"other ai-task"}]},
        "comment":{"author":{"accountId":"account-1"},"body":{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"/ai run"}]}]}}}
        """)!.AsObject();
    public static byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());
    public static string Sign(byte[] payload) => "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), payload)).ToLowerInvariant();
    public static IncomingIssue Incoming(string system = "github") => new(system, system == "github" ? "default" : "team", system == "github" ? "org/repo" : "TEAM",
        system == "github" ? "org/repo#17" : "example.atlassian.net:TEAM-17", system == "github" ? "https://github.com/org/repo/issues/17" : "https://example.atlassian.net/browse/TEAM-17",
        system == "github" ? "maintainer" : "account-1", "Task", "Untrusted acceptance", Tenant, Project);
    public static HttpResponseMessage Json(object value, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}

internal sealed class IssueRig : IDisposable
{
    public IntakePolicy Policy { get; } = IssueSamples.Policy();
    public ManualTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);
    public RecordingHandler Http { get; } = new();
    public ServiceProvider Services { get; }
    public IssueRig(Action<IntakePolicy>? configure = null, Action<IServiceCollection>? customize = null, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? interceptor = null)
    {
        configure?.Invoke(Policy);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Host=invalid;Database=unused",
            ["Messaging:Provider"] = "InMemory",
            ["Notifications:SecretKey"] = NotificationRig.Key
        }).Build();
        var services = new ServiceCollection(); services.AddLogging(); services.AddSingleton<IConfiguration>(config);
        services.AddInfrastructure(config); services.AddApplication();
        services.RemoveAll<DbContextOptions<AppDbContext>>(); services.RemoveAll<DbContextOptions>();
        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => { o.UseInMemoryDatabase(dbName); if (interceptor is not null) o.AddInterceptors(interceptor); });
        services.AddSingleton(new IssueRegistry(Policy)); services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton<IHttpClientFactory>(new FakeHttpClientFactory(Http));
        customize?.Invoke(services);
        Services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        Http.Responder = (req, _) => Task.FromResult(req.RequestUri!.AbsolutePath.EndsWith("/permission", StringComparison.Ordinal)
            ? IssueSamples.Json(new { permission = "write" }) : IssueSamples.Json(new { state = "open", labels = new[] { new { name = "ai-task" } } }));
    }
    public IServiceScope Scope(Guid? tenant = null)
    {
        var scope = Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        if (tenant is { } id) context.SetTenant(id, "test", ["work:read", "work:write"]); else context.SetSystem();
        return scope;
    }
    public async Task SeedAsync()
    {
        using var scope = Scope(); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Projects.Add(Project.Create(IssueSamples.Project, IssueSamples.Tenant, "Issue project", "https://github.com/org/repo", "reviewed-branch"));
        await db.SaveChangesAsync();
    }
    public async Task<bool> ProcessAsync(CancellationToken ct = default)
    {
        using var scope = Scope(); return await scope.ServiceProvider.GetRequiredService<IssueIntakeProcessor>().ProcessOnceAsync(ct);
    }
    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> action, Guid? tenant = null)
    {
        using var scope = Scope(tenant); return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
    public async Task AcceptAsync(string delivery = "delivery-1")
    {
        using var scope = Scope(); await scope.ServiceProvider.GetRequiredService<IIssueInbox>().AcceptAsync(IssueSamples.Incoming(), delivery, default);
    }
    public void Dispose() => Services.Dispose();
}
