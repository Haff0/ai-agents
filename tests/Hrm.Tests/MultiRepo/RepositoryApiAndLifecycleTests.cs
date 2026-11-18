using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Repositories;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Retention;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.MultiRepo;

public sealed class RepositoryApiTests : IClassFixture<MultiRepoApiFactory>
{
    private readonly MultiRepoApiFactory _factory;
    private readonly TenancyClient _client;

    public RepositoryApiTests(MultiRepoApiFactory factory)
    {
        _factory = factory;
        _client = new(factory);
        factory.Seed();
    }

    private static object Body(object? repos = null) =>
        new
        {
            title = "change contract",
            description = "update contract and consumer",
            projectId = MultiRepoApiFactory.ProjectId,
            repos = repos
                ?? new[]
                {
                    new RepoTarget(
                        "contracts",
                        MultiRepoTestRig.Url("contracts"),
                        "main",
                        "dependent"
                    ),
                    new RepoTarget(
                        "service",
                        MultiRepoTestRig.Url("service"),
                        "main",
                        "primary",
                        ["contracts"]
                    ),
                },
        };

    [Fact]
    public async Task API_persists_all_targets_returns_safe_result_and_denies_other_tenant()
    {
        var created = await _client.PostAsync(Alice, "/api/work-requests", Body());
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var id = created.Body.GetProperty("id").GetGuid();
        var result = await _client.GetAsync(Alice, $"/api/work-requests/{id}/result");
        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.Equal(2, result.Body.GetProperty("repositories").GetArrayLength());
        Assert.Equal("Incomplete", result.Body.GetProperty("linkedPullRequestState").GetString());
        Assert.DoesNotContain(
            "snapshot",
            result.Body.GetRawText(),
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _client.GetAsync(Mallory, $"/api/work-requests/{id}/result")).Status
        );
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetTenant(TenantB);
        Assert.Empty(
            await scope
                .ServiceProvider.GetRequiredService<IWorkRepository>()
                .GetRepositoriesAsync(id, default)
        );
    }

    [Fact]
    public async Task Same_idempotency_key_cannot_authorize_another_repository_set()
    {
        var key = Guid.NewGuid().ToString();
        var a = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            Body(),
            ("Idempotency-Key", key)
        );
        var b = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            Body(),
            ("Idempotency-Key", key)
        );
        Assert.Equal(a.Body.GetProperty("id").GetGuid(), b.Body.GetProperty("id").GetGuid());
        var changed = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            Body(
                new[]
                {
                    new RepoTarget("service", MultiRepoTestRig.Url("service"), "main", "primary"),
                }
            ),
            ("Idempotency-Key", key)
        );
        Assert.Equal(HttpStatusCode.Conflict, changed.Status);
    }

    [Fact]
    public async Task Idempotency_key_cannot_return_a_batch_from_another_project()
    {
        var key = Guid.NewGuid().ToString();
        var created = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            Body(),
            ("Idempotency-Key", key)
        );
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var otherProject = await _client.CreateProjectAsync(Alice, "other " + Guid.NewGuid());
        var response = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            new
            {
                title = "change contract",
                description = "same targets",
                projectId = otherProject,
                repos = new[]
                {
                    new RepoTarget(
                        "contracts",
                        MultiRepoTestRig.Url("contracts"),
                        "main",
                        "dependent"
                    ),
                    new RepoTarget(
                        "service",
                        MultiRepoTestRig.Url("service"),
                        "main",
                        "primary",
                        new[] { "contracts" }
                    ),
                },
            },
            ("Idempotency-Key", key)
        );
        Assert.Equal(HttpStatusCode.Conflict, response.Status);
    }

    [Theory]
    [InlineData("null-entry")]
    [InlineData("outside")]
    [InlineData("cycle")]
    [InlineData("unsafe-command")]
    public async Task Invalid_declarations_fail_API_admission(string scenario)
    {
        object[] repos = scenario switch
        {
            "null-entry" => [null!],
            "outside" =>
            [
                new RepoTarget("other", MultiRepoTestRig.Url("other"), "main", "primary"),
            ],
            _ =>
            [
                new RepoTarget(
                    "contracts",
                    MultiRepoTestRig.Url("contracts"),
                    "main",
                    "dependent",
                    scenario == "cycle" ? ["service"] : []
                ),
                new RepoTarget(
                    "service",
                    MultiRepoTestRig.Url("service"),
                    "main",
                    "primary",
                    ["contracts"]
                ),
            ],
        };
        var response = await _client.PostAsync(
            Alice,
            "/api/work-requests",
            new
            {
                title = "invalid",
                description = "invalid target set",
                projectId = MultiRepoApiFactory.ProjectId,
                repos,
                integrationCommands = scenario == "unsafe-command" ? new[] { "sh -c bad" } : [],
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
    }
}

public sealed class MultiRepoApiFactory : TenancyApiFactory
{
    public static readonly Guid ProjectId = Guid.Parse("37000000-0000-0000-0000-000000000001");

    protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig()
    {
        var config = new Dictionary<string, string?> { ["MultiRepo:Enabled"] = "true" };
        foreach (var (alias, index) in new[] { ("contracts", 0), ("service", 1) })
        {
            config[$"MultiRepo:Repositories:{index}:TenantId"] = TenantA.ToString();
            config[$"MultiRepo:Repositories:{index}:ProjectId"] = ProjectId.ToString();
            config[$"MultiRepo:Repositories:{index}:RepoUrl"] = MultiRepoTestRig.Url(alias);
            config[$"MultiRepo:Repositories:{index}:TokenVariable"] =
                "HRM_API_" + alias.ToUpperInvariant() + "_TOKEN";
        }
        return config;
    }

    public void Seed()
    {
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetTenant(TenantA);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Projects.Any(p => p.Id == ProjectId))
            return;
        db.Projects.Add(Project.Create(ProjectId, TenantA, "multi repo"));
        db.ProjectMembers.Add(ProjectMember.Create(ProjectId, TenantA, Alice, ProjectRole.Owner));
        db.SaveChanges();
    }
}

[Collection("WorkspaceLifecycle")]
public sealed class RepositoryLifecycleTests
{
    [Theory]
    [InlineData(RetryMode.Requeue)]
    [InlineData(RetryMode.NewRequest)]
    public async Task Retry_preserves_declarations_and_resets_only_failed_repository_execution(
        RetryMode mode
    )
    {
        using var rig = new MultiRepoTestRig();
        using var scope = rig.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var parent = await db.WorkRequests.SingleAsync();
        parent.MarkRunning();
        parent.MarkFailed("interrupted");
        var rows = await db.WorkRequestRepos.OrderBy(r => r.Alias).ToArrayAsync();
        rows[0].Pin(new string('a', 40), "[]");
        rows[0].Begin();
        rows[0].Block("failed");
        await db.SaveChangesAsync();
        var handler = new RetryWorkRequestHandler(
            scope.ServiceProvider.GetRequiredService<IWorkRepository>(),
            scope.ServiceProvider.GetRequiredService<IEventOutbox>()
        );
        var response = await handler.HandleAsync(rig.Id, mode, "test", default);
        Assert.Equal(LifecycleOutcome.Ok, response.Outcome);
        var retried = await db.WorkRequests.SingleAsync(w => w.Id == response.Id);
        Assert.Equal(parent.ReposJson, retried.ReposJson);
        var fresh = await db
            .WorkRequestRepos.Where(r => r.WorkRequestId == response.Id)
            .ToArrayAsync();
        Assert.Equal(2, fresh.Length);
        Assert.All(
            fresh,
            r =>
            {
                Assert.Equal("Pending", r.State);
                Assert.Null(r.BaseCommit);
            }
        );
        Assert.Empty(rig.Pipeline.Cli.Calls);
    }

    [Fact]
    public async Task Content_is_purged_but_open_linked_PRs_hold_metadata_until_observed_closed()
    {
        var rig = new RetentionTestRig();
        var parent = new WorkRequest(Guid.NewGuid(), "batch", "private description");
        RepoTarget[] targets =
        [
            new("lib", MultiRepoTestRig.Url("lib"), "main", "dependent"),
            new("app", MultiRepoTestRig.Url("app"), "main", "primary"),
        ];
        parent.SetRepositories(JsonSerializer.Serialize(targets), "[\"npm test\"]");
        parent.MarkRunning();
        parent.MarkCompleted("private summary");
        await using (var db = rig.NewDb())
        {
            db.WorkRequests.Add(parent);
            foreach (var target in targets)
            {
                var row = WorkRequestRepo.Create(parent.TenantId, parent.Id, target);
                row.Pin(new string('a', 40), "[\"npm test\"]");
                row.Begin();
                row.Accept(new string('a', 40), "private patch", "private context", false);
                row.RecordCommit(new string('b', 40));
                row.Link(target.RepoUrl + "/pull/1", 1, "open");
                db.WorkRequestRepos.Add(row);
            }
            await db.SaveChangesAsync();
        }
        var policy = new RetentionOptions { BatchPauseMilliseconds = 0, HardDeleteDays = 1 };
        rig.AdvanceDays(181);
        Assert.Equal(1, (await rig.NewCleaner(policy).RunOnceAsync(default)).RequestContentsPurged);
        rig.AdvanceDays(2);
        Assert.Equal(0, (await rig.NewCleaner(policy).RunOnceAsync(default)).RequestsDeleted);
        await using (var db = rig.NewDb())
        {
            Assert.Null((await db.WorkRequests.SingleAsync()).IntegrationCommandsJson);
            foreach (var row in await db.WorkRequestRepos.ToArrayAsync())
            {
                Assert.Null(row.Snapshot);
                Assert.Null(row.Context);
                Assert.Null(row.ValidationCommandsJson);
                Assert.NotNull(row.PullRequestUrl);
                row.UpdatePullRequest("merged");
            }
            await db.SaveChangesAsync();
        }
        Assert.Equal(1, (await rig.NewCleaner(policy).RunOnceAsync(default)).RequestsDeleted);
        await using var empty = rig.NewDb();
        Assert.Empty(await empty.WorkRequestRepos.ToArrayAsync());
    }
}
