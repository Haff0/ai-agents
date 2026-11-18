using System.Net;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Issues;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Issues;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Notifications;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Issues;

internal sealed class IssueApiFactory(bool enabled = true) : TenancyApiFactory
{
    public RecordingHandler Http { get; } = new();
    protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig() => new Dictionary<string, string?>
    {
        ["IssueIntake:Enabled"] = enabled.ToString(),
        ["IssueIntake:MaxPayloadBytes"] = "1024",
        ["Notifications:SecretKey"] = NotificationRig.Key,
        ["IssueIntake:Connections:0:System"] = "github",
        ["IssueIntake:Connections:0:Id"] = "default",
        ["IssueIntake:Connections:0:WebhookSecret"] = IssueSamples.Secret,
        ["IssueIntake:Connections:0:ApiToken"] = "fake-token",
        ["IssueIntake:Connections:0:Bindings:0:Resource"] = "org/repo",
        ["IssueIntake:Connections:0:Bindings:0:TenantId"] = TenantA.ToString(),
        ["IssueIntake:Connections:0:Bindings:0:ProjectId"] = IssueSamples.Project.ToString(),
        ["IssueIntake:Connections:0:Bindings:0:AllowedActors:0"] = "maintainer",
        ["IssueIntake:Connections:1:System"] = "jira",
        ["IssueIntake:Connections:1:Id"] = "team",
        ["IssueIntake:Connections:1:SiteUrl"] = "https://example.atlassian.net",
        ["IssueIntake:Connections:1:Email"] = "bot@example.com",
        ["IssueIntake:Connections:1:WebhookSecret"] = IssueSamples.Secret,
        ["IssueIntake:Connections:1:ApiToken"] = "fake-token",
        ["IssueIntake:Connections:1:Bindings:0:Resource"] = "TEAM",
        ["IssueIntake:Connections:1:Bindings:0:TenantId"] = TenantA.ToString(),
        ["IssueIntake:Connections:1:Bindings:0:ProjectId"] = IssueSamples.Project.ToString(),
        ["IssueIntake:Connections:1:Bindings:0:AllowedActors:0"] = "account-1"
    };
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(s => s.AddSingleton<IHttpClientFactory>(new FakeHttpClientFactory(Http)));
    }
    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope(); scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
    public async Task<bool> ProcessAsync()
    {
        using var scope = Services.CreateScope(); scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        return await scope.ServiceProvider.GetRequiredService<IssueIntakeProcessor>().ProcessOnceAsync(default);
    }
}

public sealed class IssueWebhookApiTests
{
    private static async Task<HttpResponseMessage> Send(HttpClient http, byte[] bytes, string system = "github", string? signature = null, string? key = null, string? contentType = "application/json")
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/" + (system == "github" ? "github-issues" : "jira-issues/team"));
        req.Content = new ByteArrayContent(bytes); if (contentType is not null) req.Content.Headers.ContentType = new(contentType);
        req.Headers.Add(system == "github" ? "X-Hub-Signature-256" : "X-Hub-Signature", signature ?? IssueSamples.Sign(bytes));
        if (system == "github") { req.Headers.Add("X-GitHub-Delivery", "11111111-2222-3333-4444-555555555555"); req.Headers.Add("X-GitHub-Event", "issues"); }
        if (key is not null) req.Headers.Add("X-Api-Key", key);
        return await http.SendAsync(req);
    }
    [Theory]
    [InlineData("github")]
    [InlineData("jira")]
    public async Task Signed_intake_is_anonymous_but_durable_encrypted_and_idempotent(string system)
    {
        using var factory = new IssueApiFactory(); using var http = factory.CreateClient();
        var body = IssueSamples.Bytes(system == "github" ? IssueSamples.GitHub() : IssueSamples.Jira());
        using var first = await Send(http, body, system); using var second = await Send(http, body, system);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode); Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.DoesNotContain("workRequest", await first.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var job = Assert.Single(await factory.DbAsync(db => db.IssueQueueJobs.ToListAsync()));
        Assert.Equal(TenancyApiFactory.TenantA, job.TenantId); Assert.StartsWith("v1.", job.Payload);
        Assert.Empty(await factory.DbAsync(db => db.WorkRequests.ToListAsync())); Assert.Empty(factory.Http.Calls);
    }
    [Theory]
    [InlineData("github")]
    [InlineData("jira")]
    public async Task Invalid_signature_is_401_and_writes_nothing(string system)
    {
        using var factory = new IssueApiFactory(); using var http = factory.CreateClient();
        var body = IssueSamples.Bytes(system == "github" ? IssueSamples.GitHub() : IssueSamples.Jira());
        using var response = await Send(http, body, system, "sha256=" + new string('0', 64));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode); Assert.Equal(0, await factory.DbAsync(db => db.IssueQueueJobs.CountAsync()));
    }
    [Fact]
    public async Task Disabled_ingress_is_404_and_never_contacts_tracker()
    {
        using var factory = new IssueApiFactory(false); using var http = factory.CreateClient();
        using var response = await Send(http, IssueSamples.Bytes(IssueSamples.GitHub()));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode); Assert.Empty(factory.Http.Calls);
    }
    [Theory]
    [InlineData("repository")]
    [InlineData("actor")]
    public async Task Outside_allowlist_is_accepted_without_creating_queue_or_leaking_tenant_info(string field)
    {
        using var factory = new IssueApiFactory(); using var http = factory.CreateClient(); var payload = IssueSamples.GitHub();
        if (field == "repository") payload["repository"]!["full_name"] = "other/repo"; else payload["sender"]!["login"] = "outsider";
        using var response = await Send(http, IssueSamples.Bytes(payload)); Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(0, await factory.DbAsync(db => db.IssueQueueJobs.CountAsync())); Assert.Empty(factory.Http.Calls);
    }
    [Fact]
    public async Task Payload_and_content_type_are_bounded_and_malformed_signed_json_is_safe_400()
    {
        using var factory = new IssueApiFactory(); using var http = factory.CreateClient();
        using var large = await Send(http, new byte[1025]); Assert.Equal((HttpStatusCode)413, large.StatusCode);
        using var text = await Send(http, Encoding.UTF8.GetBytes("{}"), contentType: "text/plain"); Assert.Equal((HttpStatusCode)415, text.StatusCode);
        using var malformed = await Send(http, Encoding.UTF8.GetBytes("{\"secret\":not-json")); Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.DoesNotContain("not-json", await malformed.Content.ReadAsStringAsync());
        Assert.Equal(0, await factory.DbAsync(db => db.IssueQueueJobs.CountAsync()));
    }
    [Fact]
    public async Task Arbitrary_api_keys_cannot_bypass_webhook_IP_limit()
    {
        using var factory = new IssueApiFactory(); using var http = factory.CreateClient(); var limited = false;
        for (var i = 0; i < 125; i++)
        {
            using var response = await Send(http, Encoding.UTF8.GetBytes("{}"), signature: "invalid", key: "arbitrary-" + i);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) { limited = true; break; }
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        Assert.True(limited); Assert.Equal(0, await factory.DbAsync(db => db.IssueQueueJobs.CountAsync()));
    }
    [Fact]
    public async Task Imported_source_is_visible_only_to_project_members_and_normal_POST_cannot_forge_it()
    {
        using var factory = new IssueApiFactory(); using var http = factory.CreateClient(); var client = new TenancyClient(factory);
        await factory.DbAsync(async db =>
        {
            db.Projects.Add(Project.Create(IssueSamples.Project, TenancyApiFactory.TenantA, "Intake", "https://github.com/org/repo", "reviewed"));
            db.ProjectMembers.Add(ProjectMember.Create(IssueSamples.Project, TenancyApiFactory.TenantA, TenancyApiFactory.Alice, ProjectRole.Owner));
            await db.SaveChangesAsync(); return 0;
        });
        using var response = await Send(http, IssueSamples.Bytes(IssueSamples.GitHub())); Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        factory.Http.Responder = (req, _) => Task.FromResult(req.RequestUri!.AbsolutePath.EndsWith("/permission", StringComparison.Ordinal)
            ? IssueSamples.Json(new { permission = "write" }) : IssueSamples.Json(new { state = "open", labels = new[] { new { name = "ai-task" } } }));
        Assert.True(await factory.ProcessAsync()); var work = Assert.Single(await factory.DbAsync(db => db.WorkRequests.ToListAsync()));
        var (ok, detail, _) = await client.GetAsync(TenancyApiFactory.Alice, $"/api/work-requests/{work.Id}/result");
        Assert.Equal(HttpStatusCode.OK, ok); Assert.Equal("org/repo#17", detail.GetProperty("externalRef").GetProperty("key").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(TenancyApiFactory.Mallory, $"/api/work-requests/{work.Id}/result")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(TenancyApiFactory.Bob, $"/api/work-requests/{work.Id}")).Status);
        var (created, normal, _) = await client.PostAsync(TenancyApiFactory.Alice, $"/api/projects/{IssueSamples.Project}/work-requests", new
        {
            title = "Normal request",
            description = "d",
            externalRef = new { system = "github", key = "org/repo#99", url = "https://github.com/org/repo/issues/99", connection = "default" }
        });
        Assert.Equal(HttpStatusCode.Created, created);
        var normalId = normal.GetProperty("id").GetGuid(); Assert.Null((await factory.DbAsync(db => db.WorkRequests.SingleAsync(w => w.Id == normalId))).ExternalRef);
    }
}
