using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Memory;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Memory;

public sealed class MemoryApiTests(TenancyApiFactory factory) : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyClient _client = new(factory);

    private async Task<Guid> Project()
    {
        var project = await _client.CreateProjectAsync(
            Alice,
            "memory-" + Guid.NewGuid().ToString("N")
        );
        await _client.AddMemberAsync(Alice, project, Bob, "Maintainer");
        await _client.AddMemberAsync(Alice, project, Carol, "Viewer");
        return project;
    }

    [Fact]
    public async Task Lifecycle_OnlyApprovedNotesSelected_EditInvalidatesApproval_StaleRevisionConflicts()
    {
        var id = await Project();
        var path = $"/api/projects/{id}/memory";
        var created = await _client.PostAsync(Bob, path, new { text = "dotnet build Release" });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.Equal("pending", created.Body.GetProperty("status").GetString());
        Assert.Contains("no-store", created.Response.Headers.CacheControl!.ToString());
        var note = created.Body.GetProperty("id").GetGuid();
        var item = path + "/" + note;
        Assert.Empty(await Selected(id));
        var approved = await _client.PostAsync(Alice, item + "/approve", new { revision = 1 });
        Assert.Equal(HttpStatusCode.OK, approved.Status);
        Assert.Single(await Selected(id));
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await _client.SendAsync(
                    Alice,
                    HttpMethod.Patch,
                    item,
                    new { revision = 1, text = "stale" }
                )
            ).Status
        );
        var edited = await _client.SendAsync(
            Alice,
            HttpMethod.Patch,
            item,
            new { revision = 2, text = "dotnet build updated" }
        );
        Assert.Equal(HttpStatusCode.OK, edited.Status);
        Assert.Equal("pending", edited.Body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, edited.Body.GetProperty("approvedBy").ValueKind);
        Assert.Empty(await Selected(id));
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _client.PostAsync(Alice, item + "/approve", new { revision = 2 })).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await _client.PostAsync(Alice, item + "/approve", new { revision = 3 })).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await _client.PostAsync(Alice, item + "/approve", new { revision = 4 })).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await _client.SendAsync(
                    Alice,
                    HttpMethod.Patch,
                    item,
                    new { revision = 4, status = "retired" }
                )
            ).Status
        );
        Assert.Empty(await Selected(id));
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _client.PostAsync(Alice, item + "/approve", new { revision = 5 })).Status
        );
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        scope
            .ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>()
            .SetTenant(TenantA, Alice);
        var audit = await db.AuditEntries.Where(x => x.TargetId == note.ToString()).ToListAsync();
        Assert.Equal(5, audit.Count);
        Assert.All(audit, x => Assert.DoesNotContain("dotnet build", x.MetadataJson ?? ""));
    }

    private async Task<IReadOnlyList<Hrm.Domain.Memory.ProjectMemoryNote>> Selected(Guid project)
    {
        using var scope = factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>()
            .SetTenant(TenantA, Alice);
        return await scope
            .ServiceProvider.GetRequiredService<IProjectMemory>()
            .SelectAsync(project, "dotnet build", default);
    }

    [Theory]
    [InlineData(Carol, HttpStatusCode.Forbidden)]
    [InlineData(Dave, HttpStatusCode.NotFound)]
    [InlineData(Mallory, HttpStatusCode.NotFound)]
    [InlineData(Legacy, HttpStatusCode.Forbidden)]
    public async Task CreationRequiresScopeAndMembership(string actor, HttpStatusCode expected)
    {
        var project = await Project();
        Assert.Equal(
            expected,
            (
                await _client.PostAsync(
                    actor,
                    $"/api/projects/{project}/memory",
                    new { text = "build advice" }
                )
            ).Status
        );
    }

    [Theory]
    [InlineData(Bob, HttpStatusCode.Forbidden)]
    [InlineData(Carol, HttpStatusCode.Forbidden)]
    [InlineData(Dave, HttpStatusCode.NotFound)]
    [InlineData(Mallory, HttpStatusCode.NotFound)]
    public async Task EditingAndApprovalRequireOwner(string actor, HttpStatusCode expected)
    {
        var id = await Project();
        var path = $"/api/projects/{id}/memory";
        var created = await _client.PostAsync(Alice, path, new { text = "build advice" });
        var item = path + "/" + created.Body.GetProperty("id").GetGuid();
        Assert.Equal(
            expected,
            (await _client.PostAsync(actor, item + "/approve", new { revision = 1 })).Status
        );
        Assert.Equal(
            expected,
            (
                await _client.SendAsync(
                    actor,
                    HttpMethod.Patch,
                    item,
                    new { revision = 1, text = "replacement" }
                )
            ).Status
        );
    }

    [Fact]
    public async Task EveryMemoryRouteIsTenantAndProjectScoped()
    {
        var id = await Project();
        var other = await Project();
        var path = $"/api/projects/{id}/memory";
        var note = (await _client.PostAsync(Alice, path, new { text = "build advice" }))
            .Body.GetProperty("id")
            .GetGuid();
        foreach (var (actor, project) in new[] { (Mallory, id), (Alice, other) })
        {
            var item = $"/api/projects/{project}/memory/{note}";
            Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(actor, item)).Status);
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await _client.PostAsync(actor, item + "/approve", new { revision = 1 })).Status
            );
            Assert.Equal(
                HttpStatusCode.NotFound,
                (
                    await _client.SendAsync(
                        actor,
                        HttpMethod.Patch,
                        item,
                        new { revision = 1, status = "retired" }
                    )
                ).Status
            );
        }
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(Mallory, path)).Status);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(Carol, path)).Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    public async Task RejectsInvalidOrSecretText(string text)
    {
        var id = await Project();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await _client.PostAsync(Alice, $"/api/projects/{id}/memory", new { text })).Status
        );
    }

    [Fact]
    public async Task RejectsOversizedTextPaginationAndStatusMutation()
    {
        var id = await Project();
        var path = $"/api/projects/{id}/memory";
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await _client.PostAsync(Alice, path, new { text = new string('x', 2001) })).Status
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await _client.GetAsync(Alice, path + "?take=101")).Status
        );
        var note = (await _client.PostAsync(Alice, path, new { text = "build advice" }))
            .Body.GetProperty("id")
            .GetGuid();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _client.SendAsync(
                    Alice,
                    HttpMethod.Patch,
                    path + "/" + note,
                    new { revision = 1, status = "approved" }
                )
            ).Status
        );
    }
}
