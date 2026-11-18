using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Diagnostics;

internal sealed class RunDiagnosticsApiFactory(bool enabled = true, string? root = null) : TenancyApiFactory
{
    public string Root { get; } = root ?? Path.Combine(Path.GetTempPath(), "hrm-diagnostics-api-" + Guid.NewGuid().ToString("N"));
    protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig() => new Dictionary<string, string?>
    {
        ["RunDiagnostics:Enabled"] = enabled.ToString(),
        ["RunDiagnostics:RootPath"] = Root,
        ["RunDiagnostics:FlushMilliseconds"] = "50"
    };
    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope(); scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
    public async Task<RunCaptureContext> SeedAsync()
    {
        return await DbAsync(async db =>
        {
            var project = Project.Create(Guid.NewGuid(), TenantA, "Diagnostics " + Guid.NewGuid());
            db.Projects.Add(project); db.ProjectMembers.Add(ProjectMember.Create(project.Id, TenantA, Alice, ProjectRole.Owner));
            var work = new WorkRequest(Guid.NewGuid(), TenantA, project.Id, "Task", "d", null, null, null); work.MarkRunning(); db.WorkRequests.Add(work);
            var run = AgentRun.Start(work.Id, "fake", "model", "T2", "WP", tenantId: TenantA); db.AgentRuns.Add(run);
            await db.SaveChangesAsync(); return new RunCaptureContext(TenantA, project.Id, work.Id, run.Id);
        });
    }
    public async Task RecordAsync(RunCaptureContext context)
    {
        await using var writer = await Services.GetRequiredService<IRunTranscriptWriter>().StartAsync(context, default);
        writer!.Append("prompt", "private project prompt"); writer.Append("stdout", "safe output"); await writer.CompleteAsync("completed");
        await Services.GetRequiredService<IArtifactStore>().PutTextAsync(context, "result.json", "{\"ok\":true}", default);
    }
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(Root) && Root.Contains("hrm-diagnostics-api-", StringComparison.Ordinal)) Directory.Delete(Root, true);
    }
}

public sealed class RunDiagnosticsApiTests
{
    private static string Route(RunCaptureContext c, bool project) => project ? $"/api/projects/{c.ProjectId}/work-requests/{c.WorkRequestId}/runs/{c.RunId}" : $"/api/work-requests/{c.WorkRequestId}/runs/{c.RunId}";
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Authorized_viewer_can_page_and_download_only_the_bound_run(bool projectRoute)
    {
        using var factory = new RunDiagnosticsApiFactory(); var context = await factory.SeedAsync(); await factory.RecordAsync(context);
        var client = new TenancyClient(factory); var route = Route(context, projectRoute);
        var (status, page, response) = await client.GetAsync(TenancyApiFactory.Alice, route + "/transcript?after=0&take=1");
        Assert.Equal(HttpStatusCode.OK, status); Assert.Single(page.GetProperty("items").EnumerateArray()); Assert.True(page.GetProperty("hasMore").GetBoolean());
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var next = page.GetProperty("nextSeq").GetInt64();
        var (_, remaining, _) = await client.GetAsync(TenancyApiFactory.Alice, route + $"/transcript?after={next}&take=100");
        Assert.DoesNotContain(remaining.GetProperty("items").EnumerateArray(), e => e.GetProperty("seq").GetInt64() <= next);
        var (listStatus, list, _) = await client.GetAsync(TenancyApiFactory.Alice, route + "/artifacts"); Assert.Equal(HttpStatusCode.OK, listStatus);
        Assert.Equal(2, list.GetArrayLength()); Assert.DoesNotContain(factory.Root, list.GetRawText());
        var (download, _, file) = await client.GetAsync(TenancyApiFactory.Alice, route + "/artifacts/result.json");
        Assert.Equal(HttpStatusCode.OK, download); Assert.Equal("application/octet-stream", file.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition!.DispositionType); Assert.Equal("{\"ok\":true}", await file.Content.ReadAsStringAsync());
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tenant_or_project_outsiders_cannot_read_list_follow_or_download(bool projectRoute)
    {
        using var factory = new RunDiagnosticsApiFactory(); var context = await factory.SeedAsync(); await factory.RecordAsync(context);
        var client = new TenancyClient(factory); var route = Route(context, projectRoute);
        foreach (var subject in new[] { TenancyApiFactory.Bob, TenancyApiFactory.Mallory })
            foreach (var suffix in new[] { "/transcript", "/transcript?follow=true", "/artifacts", "/artifacts/transcript.jsonl" })
            {
                var (status, _, response) = await client.GetAsync(subject, route + suffix);
                Assert.Equal(HttpStatusCode.NotFound, status); Assert.DoesNotContain("private project prompt", await response.Content.ReadAsStringAsync());
            }
        var other = await factory.SeedAsync();
        var mismatched = context with { RunId = other.RunId };
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(TenancyApiFactory.Alice, Route(mismatched, projectRoute) + "/transcript")).Status);
    }
    [Theory]
    [InlineData("after=-1")]
    [InlineData("take=0")]
    [InlineData("take=201")]
    public async Task Cursor_and_page_limits_are_validated(string query)
    {
        using var factory = new RunDiagnosticsApiFactory(); var context = await factory.SeedAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await new TenancyClient(factory).GetAsync(TenancyApiFactory.Alice, Route(context, false) + "/transcript?" + query)).Status);
    }
    [Fact]
    public async Task Follow_resumes_with_LastEventId_without_duplicates_and_ends_when_capture_is_sealed()
    {
        using var factory = new RunDiagnosticsApiFactory(); var context = await factory.SeedAsync(); await factory.RecordAsync(context);
        var (status, _, response) = await new TenancyClient(factory).GetAsync(TenancyApiFactory.Alice, Route(context, false) + "/transcript?follow=true", ("Last-Event-ID", "1"));
        Assert.Equal(HttpStatusCode.OK, status); Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
        var text = await response.Content.ReadAsStringAsync(); Assert.DoesNotContain("id: 1\n", text); Assert.Contains("id: 2\n", text); Assert.Contains("event: end", text);
    }
    [Fact]
    public async Task Follow_started_before_first_checkpoint_waits_for_the_running_run()
    {
        using var factory = new RunDiagnosticsApiFactory(); var context = await factory.SeedAsync(); using var http = factory.CreateClient();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Get, Route(context, false) + "/transcript?follow=true");
        request.Headers.Add("X-Api-Key", TenancyApiFactory.KeyOf(TenancyApiFactory.Alice));
        var reading = http.SendAsync(request, stop.Token);
        await Task.Delay(100, stop.Token); await factory.RecordAsync(context);
        using var response = await reading; var text = await response.Content.ReadAsStringAsync(stop.Token);
        Assert.Contains("private project prompt", text); Assert.Contains("event: end", text);
    }
    [Fact]
    public async Task Disabled_capture_has_no_read_endpoints_even_when_the_run_exists()
    {
        using var factory = new RunDiagnosticsApiFactory(false); var context = await factory.SeedAsync(); var client = new TenancyClient(factory);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(TenancyApiFactory.Alice, Route(context, false) + "/artifacts")).Status);
    }
    [Fact]
    public async Task Scope_header_or_route_cannot_repoint_a_run_to_another_project()
    {
        using var factory = new RunDiagnosticsApiFactory(); var context = await factory.SeedAsync(); var other = await factory.SeedAsync();
        var client = new TenancyClient(factory);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(TenancyApiFactory.Alice, Route(context, false) + "/transcript", ("X-Project-Id", other.ProjectId.ToString()))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(TenancyApiFactory.Alice, Route(context with { ProjectId = other.ProjectId }, true) + "/artifacts")).Status);
    }
    [Fact]
    public void Storage_nested_in_an_AI_workspace_is_rejected_at_startup()
    {
        var root = Path.Combine(Path.GetTempPath(), "hrm-workspaces", "unsafe-evidence");
        using var factory = new RunDiagnosticsApiFactory(root: root);
        var failure = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("outside AI workspaces", failure.ToString());
    }
}
