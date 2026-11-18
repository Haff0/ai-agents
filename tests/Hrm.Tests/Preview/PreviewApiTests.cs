using System.Net;
using System.Net.Http.Json;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Preview;

public sealed class PreviewApiTests(TenancyApiFactory factory) : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyClient _client = new(factory);

    private async Task<Guid> Project()
    {
        var id = await _client.CreateProjectAsync(Alice, "preview-" + Guid.NewGuid().ToString("N"));
        await _client.AddMemberAsync(Alice, id, Bob, "Maintainer");
        await _client.AddMemberAsync(Alice, id, Carol, "Viewer");
        return id;
    }

    [Fact]
    public async Task DedicatedAndDryRunCreateReturnSamePreview_ConfirmationQueuesSnapshot()
    {
        var project = await Project();
        var body = new
        {
            title = "Task",
            description = "Implement a missing check",
            projectId = project,
        };
        var preview = await _client.PostAsync(Alice, "/api/work-requests/preview", body);
        Assert.Equal(HttpStatusCode.OK, preview.Status);
        var id = preview.Body.GetProperty("id").GetGuid();
        Assert.Contains("no-store", preview.Response.Headers.CacheControl!.ToString());
        var dry = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            new
            {
                title = "Task",
                description = "Implement a missing check",
                projectId = project,
                dryRun = true,
            }
        );
        Assert.Equal(HttpStatusCode.OK, dry.Status);
        Assert.Equal(id, dry.Body.GetProperty("id").GetGuid());
        Assert.True(dry.Body.GetProperty("cacheHit").GetBoolean());
        var before = await _client.GetAsync(Alice, $"/api/projects/{project}/work-requests");
        Assert.Empty(before.Body.GetProperty("items").EnumerateArray());
        var changed = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            new
            {
                title = "Changed",
                description = "Implement a missing check",
                projectId = project,
                previewId = id,
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, changed.Status);
        var created = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            new
            {
                title = "Task",
                description = "Implement a missing check",
                projectId = project,
                previewId = id,
            },
            ("Idempotency-Key", "confirm-" + id)
        );
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var repeat = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            new
            {
                title = "Task",
                description = "Implement a missing check",
                projectId = project,
                previewId = id,
            },
            ("Idempotency-Key", "confirm-" + id)
        );
        Assert.Equal(
            created.Body.GetProperty("id").GetGuid(),
            repeat.Body.GetProperty("id").GetGuid()
        );
        using var scope = factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, Alice);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = await db.WorkRequests.SingleAsync(w => w.ProjectId == project);
        Assert.Equal(id, work.PreviewId);
        Assert.Equal(preview.Body.GetProperty("plan").GetString(), work.PreviewPlan);
        Assert.Empty(await db.AgentRuns.Where(r => r.WorkRequestId == work.Id).ToListAsync());
    }

    [Theory]
    [InlineData(Carol, HttpStatusCode.Forbidden)]
    [InlineData(Dave, HttpStatusCode.NotFound)]
    [InlineData(Mallory, HttpStatusCode.NotFound)]
    public async Task PreviewAndDryRunRequireCreatePermission(string actor, HttpStatusCode status)
    {
        var project = await Project();
        foreach (
            var path in new[]
            {
                "/api/work-requests/preview",
                $"/api/projects/{project}/work-requests/preview",
                "/api/work-requests",
            }
        )
        {
            var result = await _client.PostAsync(
                actor,
                path,
                new
                {
                    title = "Task",
                    description = "Do work",
                    projectId = project,
                    dryRun = true,
                }
            );
            Assert.Equal(status, result.Status);
        }
    }

    [Fact]
    public async Task EveryRetrievalAndConfirmationIsCreatorProjectAndTenantScoped()
    {
        var project = await Project();
        var other = await Project();
        var preview = await _client.PostAsync(
            Alice,
            $"/api/projects/{project}/work-requests/preview",
            new { title = "Task", description = "Do work" }
        );
        var id = preview.Body.GetProperty("id").GetGuid();
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await _client.GetAsync(
                    Alice,
                    $"/api/work-requests/previews/{id}",
                    ("X-Project-Id", project.ToString())
                )
            ).Status
        );
        foreach (var (actor, pid) in new[] { (Bob, project), (Mallory, project), (Alice, other) })
        {
            Assert.Equal(
                HttpStatusCode.NotFound,
                (
                    await _client.GetAsync(
                        actor,
                        $"/api/projects/{pid}/work-requests/previews/{id}"
                    )
                ).Status
            );
            Assert.Equal(
                HttpStatusCode.NotFound,
                (
                    await _client.PostAsync(
                        actor,
                        "/api/work-requests",
                        new
                        {
                            title = "Task",
                            description = "Do work",
                            projectId = pid,
                            previewId = id,
                        }
                    )
                ).Status
            );
        }
    }

    [Fact]
    public async Task ExpiredPreviewReturnsGoneAndCannotQueue()
    {
        var project = await Project();
        var response = await _client.PostAsync(
            Alice,
            "/api/work-requests/preview",
            new
            {
                title = "Task",
                description = "Do work",
                projectId = project,
            }
        );
        var id = response.Body.GetProperty("id").GetGuid();
        using (var scope = factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(TenantA, Alice);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.PlanPreviews.SingleAsync(x => x.Id == id);
            db.Entry(row).Property(x => x.ExpiresUtc).CurrentValue = DateTime.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
        }
        Assert.Equal(
            HttpStatusCode.Gone,
            (
                await _client.GetAsync(
                    Alice,
                    $"/api/projects/{project}/work-requests/previews/{id}"
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.Gone,
            (
                await _client.PostAsync(
                    Alice,
                    "/api/work-requests",
                    new
                    {
                        title = "Task",
                        description = "Do work",
                        projectId = project,
                        previewId = id,
                    }
                )
            ).Status
        );
    }

    [Fact]
    public async Task InvalidInputAndConflictingProjectFlagsCannotCreatePreview()
    {
        var project = await Project();
        var other = await Project();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _client.PostAsync(
                    Alice,
                    $"/api/projects/{project}/work-requests/preview",
                    new
                    {
                        title = "T",
                        description = "D",
                        projectId = other,
                    }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _client.PostAsync(
                    Alice,
                    "/api/work-requests",
                    new
                    {
                        title = "T",
                        description = "D",
                        projectId = project,
                        dryRun = true,
                        previewId = Guid.NewGuid(),
                    }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _client.PostAsync(
                    Alice,
                    "/api/work-requests/preview",
                    new
                    {
                        title = "T",
                        description = "D",
                        projectId = project,
                        branch = "../bad",
                    }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _client.PostAsync(
                    Alice,
                    "/api/work-requests/preview",
                    new
                    {
                        title = "T",
                        description = "D",
                        projectId = project,
                        mode = "execute-all",
                    }
                )
            ).Status
        );
        using var client = factory.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (
                await client.PostAsJsonAsync(
                    "/api/work-requests/preview",
                    new { title = "T", description = "D" }
                )
            ).StatusCode
        );
    }
}
