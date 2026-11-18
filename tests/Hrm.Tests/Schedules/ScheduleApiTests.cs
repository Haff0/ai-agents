using System.Net;
using Hrm.Application.Abstractions.Schedules;
using Hrm.Tests.Tenancy;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Schedules;

public sealed class ScheduleApiTests(TenancyApiFactory factory) : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyClient client = new(factory);

    private async Task<Guid> Project(bool configured = true)
    {
        var id = await client.CreateProjectAsync(
            Alice,
            "schedule-" + Guid.NewGuid().ToString("N"),
            configured
                ? new
                {
                    schemaVersion = 1,
                    git = new { provider = "github", openPullRequest = true },
                }
                : null,
            "https://github.com/example/repository",
            "main"
        );
        await client.AddMemberAsync(Alice, id, Bob, "Maintainer");
        await client.AddMemberAsync(Alice, id, Carol, "Viewer");
        return id;
    }

    private static ScheduleDefinition Definition(Guid project) =>
        new(
            project,
            "Weekly",
            "0 9 * * 1",
            "Asia/Bangkok",
            null,
            null,
            null,
            true,
            2,
            10,
            TemplateId: "nuget-patch-minor"
        );

    private async Task<Guid> Create(Guid project)
    {
        var result = await client.PostAsync(Alice, "/api/schedules", Definition(project));
        Assert.Equal(HttpStatusCode.Created, result.Status);
        return result.Body.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task CrudTemplatesRunNowAndRequestSourceRoundTrip()
    {
        var project = await Project();
        var id = await Create(project);
        var path = $"/api/schedules/{id}";
        var templates = await client.GetAsync(Alice, "/api/schedules/templates");
        Assert.Equal(2, templates.Body.GetArrayLength());
        var get = await client.GetAsync(Carol, path);
        Assert.Equal(HttpStatusCode.OK, get.Status);
        Assert.Contains("no-store", get.Response.Headers.CacheControl!.ToString());
        Assert.Contains("existing major", get.Body.GetProperty("requestTemplate").GetString());
        var run = await client.PostAsync(
            Bob,
            path + "/run-now",
            headers: ("Idempotency-Key", "first")
        );
        Assert.Equal(HttpStatusCode.OK, run.Status);
        var work = run.Body.GetProperty("workRequestId").GetGuid();
        var repeat = await client.PostAsync(
            Bob,
            path + "/run-now",
            headers: ("Idempotency-Key", "first")
        );
        Assert.Equal(run.Body.GetProperty("id").GetGuid(), repeat.Body.GetProperty("id").GetGuid());
        var detail = await client.GetAsync(Alice, $"/api/work-requests/{work}");
        Assert.Equal("scheduled", detail.Body.GetProperty("source").GetString());
        Assert.Equal(id, detail.Body.GetProperty("scheduleId").GetGuid());
        Assert.Equal(1, (await client.GetAsync(Carol, path + "/runs")).Body.GetArrayLength());
        var latest = await client.GetAsync(Alice, path);
        var revision = latest.Body.GetProperty("revision").GetInt64();
        var patch = await client.SendAsync(
            Alice,
            HttpMethod.Patch,
            path,
            new
            {
                revision,
                enabled = false,
                name = "Paused",
            }
        );
        Assert.Equal(HttpStatusCode.OK, patch.Status);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await client.SendAsync(
                    Alice,
                    HttpMethod.Patch,
                    path,
                    new { revision, enabled = true }
                )
            ).Status
        );
        var disabled = await client.PostAsync(
            Bob,
            path + "/run-now",
            headers: ("Idempotency-Key", "disabled")
        );
        Assert.Equal("Disabled", disabled.Body.GetProperty("reason").GetString());
        latest = await client.GetAsync(Alice, path);
        revision = latest.Body.GetProperty("revision").GetInt64();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await client.DeleteAsync(Alice, path + "?revision=" + revision)).Status
        );
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Alice, path)).Status);
        Assert.Empty(
            (
                await client.GetAsync(Alice, "/api/schedules?projectId=" + project)
            ).Body.EnumerateArray()
        );
    }

    [Theory]
    [InlineData(Mallory)]
    [InlineData(Dave)]
    public async Task TenantAndNonmemberCannotDiscoverReadEditDeleteFireOrReadHistory(
        string subject
    )
    {
        var project = await Project();
        var id = await Create(project);
        var path = $"/api/schedules/{id}";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(subject, path)).Status);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(subject, path + "/runs")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await client.SendAsync(
                    subject,
                    HttpMethod.Patch,
                    path,
                    new { revision = 2, enabled = false }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.DeleteAsync(subject, path + "?revision=2")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await client.PostAsync(
                    subject,
                    path + "/run-now",
                    headers: ("Idempotency-Key", "x")
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsync(subject, "/api/schedules", Definition(project))).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(subject, "/api/schedules?projectId=" + project)).Status
        );
        var list = await client.GetAsync(subject, "/api/schedules");
        Assert.DoesNotContain(
            list.Body.EnumerateArray(),
            row => row.GetProperty("id").GetGuid() == id
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await client.GetAsync(subject, "/api/schedules/templates")).Status
        );
    }

    [Theory]
    [InlineData(Bob)]
    [InlineData(Carol)]
    public async Task OnlyOwnerManagesScheduleAndViewerCannotRun(string subject)
    {
        var project = await Project();
        var id = await Create(project);
        var path = $"/api/schedules/{id}";
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await client.PostAsync(subject, "/api/schedules", Definition(project))).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await client.SendAsync(
                    subject,
                    HttpMethod.Patch,
                    path,
                    new { revision = 2, enabled = false }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await client.DeleteAsync(subject, path + "?revision=2")).Status
        );
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(subject, path + "/runs")).Status);
        if (subject == Carol)
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (
                    await client.PostAsync(
                        subject,
                        path + "/run-now",
                        headers: ("Idempotency-Key", "x")
                    )
                ).Status
            );
    }

    [Theory]
    [InlineData("cron")]
    [InlineData("timezone")]
    [InlineData("budget")]
    [InlineData("precision")]
    [InlineData("concurrency")]
    [InlineData("secretRemote")]
    [InlineData("branch")]
    [InlineData("template")]
    public async Task InvalidDefinitionsFailBeforePersistence(string kind)
    {
        var project = await Project();
        var d = Definition(project);
        d = kind switch
        {
            "cron" => d with { CronExpression = "bad" },
            "timezone" => d with { TimeZone = "bad/zone" },
            "budget" => d with { MaxBudgetPerMonth = 1 },
            "precision" => d with { MaxBudgetPerRun = 0.0000001m },
            "concurrency" => d with { ConcurrencyLimit = 2 },
            "secretRemote" => d with { RepoUrl = "https://token@github.com/example/repository" },
            "branch" => d with { Branch = "main..other" },
            _ => d with { TemplateId = "missing" },
        };
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.PostAsync(Alice, "/api/schedules", d)).Status
        );
        Assert.Empty(
            (
                await client.GetAsync(Alice, "/api/schedules?projectId=" + project)
            ).Body.EnumerateArray()
        );
    }

    [Fact]
    public async Task MissingPublishingConfigurationAndManualKeyFailClearly()
    {
        var project = await Project(configured: false);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await client.PostAsync(Alice, "/api/schedules", Definition(project))).Status
        );
        var configured = await Project();
        var id = await Create(configured);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.PostAsync(Alice, $"/api/schedules/{id}/run-now")).Status
        );
    }
}
