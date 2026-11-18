using System.Net;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Tenancy;

/// <summary>Plan 015 phase 3: ma trận vai trò × hành động được thực thi ở API.</summary>
public sealed class ProjectRolesApiTests : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyApiFactory _factory;
    private readonly TenancyClient _c;

    public ProjectRolesApiTests(TenancyApiFactory factory)
    {
        _factory = factory;
        _c = new TenancyClient(factory);
    }

    /// <summary>Alice = owner, Bob = maintainer, Carol = viewer, Dave = không phải thành viên (cùng tenant, đủ scope).</summary>
    private async Task<(Guid Project, Guid WorkRequest)> SetupAsync(string name)
    {
        var project = await _c.CreateProjectAsync(Alice, name);
        await _c.AddMemberAsync(Alice, project, Bob, "Maintainer");
        await _c.AddMemberAsync(Alice, project, Carol, "Viewer");
        var wr = await _c.CreateWorkRequestAsync(Alice, project, "seed");
        return (project, wr);
    }

    [Fact]
    public async Task Viewer_CanOnlyRead()
    {
        var (project, wr) = await SetupAsync("roles-viewer");

        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.GetAsync(Carol, $"/api/projects/{project}")).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.GetAsync(Carol, $"/api/projects/{project}/members")).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.GetAsync(Carol, $"/api/projects/{project}/work-requests")).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.GetAsync(Carol, $"/api/work-requests/{wr}")).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.GetAsync(Carol, $"/api/work-requests/{wr}/result")).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await _c.PostAsync(
                    Carol,
                    "/api/code-search/query",
                    new { query = "q" },
                    ("X-Project-Id", project.ToString())
                )
            ).Status
        );

        // Không chạy, không đổi cấu hình, không quản lý thành viên.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await _c.PostAsync(
                    Carol,
                    $"/api/projects/{project}/work-requests",
                    new { title = "t", description = "d" }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _c.PostAsync(Carol, $"/api/work-requests/{wr}/cancel")).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _c.PostAsync(Carol, $"/api/work-requests/{wr}/retry")).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _c.PutAsync(Carol, $"/api/projects/{project}", new { name = "renamed" })).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await _c.PostAsync(
                    Carol,
                    $"/api/projects/{project}/members",
                    new { subjectId = Dave, role = "Viewer" }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _c.DeleteAsync(Carol, $"/api/projects/{project}/members/{Bob}")).Status
        );
    }

    [Fact]
    public async Task Maintainer_CanRun_ButNotConfigure()
    {
        var (project, wr) = await SetupAsync("roles-maintainer");

        var created = await _c.PostAsync(
            Bob,
            $"/api/projects/{project}/work-requests",
            new { title = "by-bob", description = "d" }
        );
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var bobWr = created.Body.GetProperty("id").GetGuid();

        Assert.Equal(
            HttpStatusCode.Accepted,
            (await _c.PostAsync(Bob, $"/api/work-requests/{bobWr}/cancel")).Status
        );
        Assert.Equal(
            HttpStatusCode.Accepted,
            (await _c.PostAsync(Bob, $"/api/work-requests/{wr}/cancel")).Status
        );
        Assert.Equal(
            HttpStatusCode.Accepted,
            (await _c.PostAsync(Bob, $"/api/work-requests/{wr}/retry")).Status
        );

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _c.PutAsync(Bob, $"/api/projects/{project}", new { name = "renamed" })).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await _c.PostAsync(
                    Bob,
                    $"/api/projects/{project}/members",
                    new { subjectId = Dave, role = "Maintainer" }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _c.DeleteAsync(Bob, $"/api/projects/{project}/members/{Carol}")).Status
        );
    }

    [Fact]
    public async Task Owner_CanConfigureAndManageMembers()
    {
        var (project, _) = await SetupAsync("roles-owner");

        var put = await _c.PutAsync(
            Alice,
            $"/api/projects/{project}",
            new
            {
                name = "roles-owner-2",
                repoUrl = "https://example.com/r.git",
                defaultBranch = "develop",
            }
        );
        Assert.Equal(HttpStatusCode.OK, put.Status);
        Assert.Equal("roles-owner-2", put.Body.GetProperty("name").GetString());
        Assert.Equal("develop", put.Body.GetProperty("defaultBranch").GetString());

        // Nâng Carol lên maintainer: giờ chạy được.
        await _c.AddMemberAsync(Alice, project, Carol, "Maintainer");
        Assert.Equal(
            HttpStatusCode.Created,
            (
                await _c.PostAsync(
                    Carol,
                    $"/api/projects/{project}/work-requests",
                    new { title = "t", description = "d" }
                )
            ).Status
        );

        // Gỡ Bob: mất quyền (project trở nên vô hình với Bob, 404).
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _c.DeleteAsync(Alice, $"/api/projects/{project}/members/{Bob}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(Bob, $"/api/projects/{project}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.DeleteAsync(Alice, $"/api/projects/{project}/members/{Bob}")).Status
        );
    }

    [Fact]
    public async Task NonMember_SeesNothing_NotEvenExistence()
    {
        var (project, wr) = await SetupAsync("roles-outsider");

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(Dave, $"/api/projects/{project}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(Dave, $"/api/projects/{project}/members")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(Dave, $"/api/work-requests/{wr}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.PostAsync(Dave, $"/api/work-requests/{wr}/cancel")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await _c.PostAsync(
                    Dave,
                    $"/api/projects/{project}/work-requests",
                    new { title = "t", description = "d" }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.PutAsync(Dave, $"/api/projects/{project}", new { name = "x" })).Status
        );

        // Không xuất hiện trong danh sách project hay work request.
        var (_, projects, _) = await _c.GetAsync(Dave, "/api/projects");
        Assert.DoesNotContain(
            projects.EnumerateArray(),
            p => p.GetProperty("id").GetGuid() == project
        );
        var (_, wrs, _) = await _c.GetAsync(Dave, "/api/work-requests");
        Assert.DoesNotContain(
            wrs.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("id").GetGuid() == wr
        );
    }

    [Fact]
    public async Task ListOfWorkRequests_CoversOnlyReadableProjects()
    {
        var (projectA, wrA) = await SetupAsync("roles-list-a");
        var projectB = await _c.CreateProjectAsync(Alice, "roles-list-b"); // Carol không thuộc project này
        var wrB = await _c.CreateWorkRequestAsync(Alice, projectB, "only-alice");

        var (_, carolList, _) = await _c.GetAsync(Carol, "/api/work-requests?take=100");
        var ids = carolList
            .GetProperty("items")
            .EnumerateArray()
            .Select(i => i.GetProperty("id").GetGuid())
            .ToList();
        Assert.Contains(wrA, ids);
        Assert.DoesNotContain(wrB, ids);

        var (_, aliceList, _) = await _c.GetAsync(Alice, "/api/work-requests?take=100");
        var aliceIds = aliceList
            .GetProperty("items")
            .EnumerateArray()
            .Select(i => i.GetProperty("id").GetGuid())
            .ToList();
        Assert.Contains(wrA, aliceIds);
        Assert.Contains(wrB, aliceIds);

        // Lọc theo project qua route/header.
        var (_, viaRoute, _) = await _c.GetAsync(Alice, $"/api/projects/{projectB}/work-requests");
        Assert.All(
            viaRoute.GetProperty("items").EnumerateArray(),
            i => Assert.Equal(projectB, i.GetProperty("projectId").GetGuid())
        );
        var (_, viaHeader, _) = await _c.GetAsync(
            Alice,
            "/api/work-requests",
            ("X-Project-Id", projectB.ToString())
        );
        Assert.All(
            viaHeader.GetProperty("items").EnumerateArray(),
            i => Assert.Equal(projectB, i.GetProperty("projectId").GetGuid())
        );
    }

    [Fact]
    public async Task WorkRequestOfAnotherProject_IsNotReachableThroughWrongProjectRoute()
    {
        var (projectA, wrA) = await SetupAsync("roles-route-a");
        var projectB = await _c.CreateProjectAsync(Alice, "roles-route-b");

        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.GetAsync(Alice, $"/api/projects/{projectA}/work-requests/{wrA}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(Alice, $"/api/projects/{projectB}/work-requests/{wrA}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await _c.GetAsync(
                    Alice,
                    $"/api/work-requests/{wrA}",
                    ("X-Project-Id", projectB.ToString())
                )
            ).Status
        );
    }

    [Fact]
    public async Task ProjectIdResolution_RouteHeaderAndDefault()
    {
        var project = await _c.CreateProjectAsync(Alice, "resolve-me");

        // Header
        var viaHeader = await _c.PostAsync(
            Alice,
            "/api/work-requests",
            new { title = "t", description = "d" },
            ("X-Project-Id", project.ToString())
        );
        Assert.Equal(HttpStatusCode.Created, viaHeader.Status);
        Assert.Equal(project, viaHeader.Body.GetProperty("projectId").GetGuid());
        Assert.False(viaHeader.Response.Headers.Contains("X-Hrm-Warning"));

        // Route trùng header
        Assert.Equal(
            HttpStatusCode.Created,
            (
                await _c.PostAsync(
                    Alice,
                    $"/api/projects/{project}/work-requests",
                    new { title = "t", description = "d" },
                    ("X-Project-Id", project.ToString())
                )
            ).Status
        );

        // Route khác header → 400
        var other = await _c.CreateProjectAsync(Alice, "resolve-other");
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _c.PostAsync(
                    Alice,
                    $"/api/projects/{project}/work-requests",
                    new { title = "t", description = "d" },
                    ("X-Project-Id", other.ToString())
                )
            ).Status
        );

        // Header không phải GUID → 400
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _c.PostAsync(
                    Alice,
                    "/api/work-requests",
                    new { title = "t", description = "d" },
                    ("X-Project-Id", "nope")
                )
            ).Status
        );

        // Thiếu cả hai → project mặc định + cảnh báo chuyển tiếp
        var defaulted = await _c.PostAsync(
            Alice,
            "/api/work-requests",
            new { title = "t", description = "d" }
        );
        Assert.Equal(HttpStatusCode.Created, defaulted.Status);
        Assert.True(defaulted.Response.Headers.Contains("X-Hrm-Warning"));
        var defaultProject = defaulted.Body.GetProperty("projectId").GetGuid();
        var (_, got, _) = await _c.GetAsync(Alice, $"/api/projects/{defaultProject}");
        Assert.True(got.GetProperty("isDefault").GetBoolean());
    }

    [Fact]
    public async Task LegacyKeyWithoutMembership_StillUsesDefaultProject()
    {
        // Client cũ (không TenantId, chỉ work:*) vẫn tạo/đọc được ở project mặc định mà không cần là thành viên.
        var id = await _c.CreateWorkRequestAsync(Legacy, title: "legacy");
        var (status, body, _) = await _c.GetAsync(Legacy, $"/api/work-requests/{id}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(
            Hrm.Domain.Tenancy.DefaultIds.ProjectId,
            body.GetProperty("projectId").GetGuid()
        );

        // Nhưng không thấy project tường minh của tenant khác, và không gọi được API project (thiếu scope project:*).
        Assert.Equal(HttpStatusCode.Forbidden, (await _c.GetAsync(Legacy, "/api/projects")).Status);
    }

    [Fact]
    public async Task ProjectManagement_ValidatesInputAndProtectsLastOwner()
    {
        var project = await _c.CreateProjectAsync(Alice, "validate-me");

        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _c.PostAsync(Alice, "/api/projects", new { name = "validate-me" })).Status
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _c.PostAsync(
                    Alice,
                    "/api/projects",
                    new { name = "x", defaultBranch = "bad branch!" }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _c.PostAsync(
                    Alice,
                    "/api/projects",
                    new { name = "y", repoUrl = "not a url" }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await _c.PostAsync(Alice, "/api/projects", new { name = "" })).Status
        );

        // Role không hợp lệ.
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await _c.PostAsync(
                    Alice,
                    $"/api/projects/{project}/members",
                    new { subjectId = Bob, role = "Admin" }
                )
            ).Status
        );

        // Owner duy nhất không tự hạ vai trò hay tự gỡ mình.
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await _c.PostAsync(
                    Alice,
                    $"/api/projects/{project}/members",
                    new { subjectId = Alice, role = "Viewer" }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _c.DeleteAsync(Alice, $"/api/projects/{project}/members/{Alice}")).Status
        );

        // Có owner thứ hai thì được.
        await _c.AddMemberAsync(Alice, project, Bob, "Owner");
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await _c.DeleteAsync(Alice, $"/api/projects/{project}/members/{Alice}")).Status
        );

        // Tên trùng chỉ trong cùng tenant: tenant B tạo cùng tên được.
        var other = await _c.PostAsync(Mallory, "/api/projects", new { name = "validate-me" });
        Assert.Equal(HttpStatusCode.Created, other.Status);
    }

    [Fact]
    public async Task ProjectDefaults_FillRepoAndBranchOfNewRequests()
    {
        var project = await _c.CreateProjectAsync(
            Alice,
            "defaults-fill",
            repoUrl: "https://example.com/repo.git",
            branch: "develop"
        );

        var id = await _c.CreateWorkRequestAsync(Alice, project, "t");
        var (_, body, _) = await _c.GetAsync(Alice, $"/api/work-requests/{id}");
        Assert.Equal("https://example.com/repo.git", body.GetProperty("repoUrl").GetString());
        Assert.Equal("develop", body.GetProperty("branch").GetString());

        // Request nêu rõ thì giữ nguyên.
        var (st, created, _) = await _c.PostAsync(
            Alice,
            $"/api/projects/{project}/work-requests",
            new
            {
                title = "t",
                description = "d",
                repoUrl = "https://example.com/other.git",
                branch = "hotfix",
            }
        );
        Assert.Equal(HttpStatusCode.Created, st);
        var (_, body2, _) = await _c.GetAsync(
            Alice,
            $"/api/work-requests/{created.GetProperty("id").GetGuid()}"
        );
        Assert.Equal("https://example.com/other.git", body2.GetProperty("repoUrl").GetString());
        Assert.Equal("hotfix", body2.GetProperty("branch").GetString());
    }
}
