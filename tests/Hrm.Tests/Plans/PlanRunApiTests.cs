using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Plans;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 8: tạo/xem PlanRun, sửa DAG và cổng duyệt theo snapshot (host API đầy đủ, DB in-memory).</summary>
public sealed class PlanRunApiTests : IAsyncLifetime
{
    private const string GoodPlan = """
        # Demo plan
        - **Trạng thái:** approved

        ## 1. Mục tiêu
        Demo.

        ### Phase 1 — Domain
        - **Việc:** add entity
        - **File/Project đụng tới:** `Hrm.Domain/Demo/*`
        - **Kiểm chứng:** unit tests
        - **Độ phức tạp ước tính:** 2

        ### Phase 2 — Api
        - **Việc:** add controller
        - **File/Project đụng tới:** `Hrm.Api/Controllers/DemoController.cs`
        - **Kiểm chứng:** endpoint tests
        - **Độ phức tạp ước tính:** 3
        """;

    private const string BadPlan = """
        # Bad plan
        - **Trạng thái:** approved

        ### Phase 1 — No files
        - **Việc:** something
        - **Kiểm chứng:** none
        - **Độ phức tạp ước tính:** 2
        """;

    private readonly TenancyApiFactory _factory = new();
    private TenancyClient _c = null!;
    private Guid _project;

    public async Task InitializeAsync()
    {
        _c = new TenancyClient(_factory);
        _project = await _c.CreateProjectAsync(
            Alice,
            "Plans",
            repoUrl: "https://example.com/r.git"
        );
        await _c.AddMemberAsync(Alice, _project, Bob, "Maintainer");
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private string Path(string suffix = "") => $"/api/projects/{_project}/plan-runs{suffix}";

    private static object Body(string content, string planId = "901-demo", decimal budget = 5m) =>
        new
        {
            source = "content",
            planId,
            content,
            budgetUsd = budget,
            maxRuns = 50,
        };

    private async Task<JsonElement> CreateAsync(
        string content = GoodPlan,
        string planId = "901-demo"
    )
    {
        var (status, body, _) = await _c.PostAsync(Alice, Path(), Body(content, planId));
        Assert.True(status == HttpStatusCode.Created, $"{status}: {body}");
        return body;
    }

    private static string HashOf(JsonElement detail) =>
        detail.GetProperty("dag").GetProperty("hash").GetString()!;

    private static Guid IdOf(JsonElement detail) =>
        detail.GetProperty("run").GetProperty("id").GetGuid();

    [Fact]
    public async Task Create_returns_a_draft_with_dag_issues_and_no_package_runs()
    {
        var detail = await CreateAsync();
        var run = detail.GetProperty("run");
        Assert.Equal("Draft", run.GetProperty("state").GetString());
        Assert.Equal("901-demo", run.GetProperty("planId").GetString());
        Assert.Equal(1, run.GetProperty("dagVersion").GetInt32());
        Assert.Equal(5m, run.GetProperty("budgetUsd").GetDecimal());
        var dag = detail.GetProperty("dag");
        Assert.Equal(64, HashOf(detail).Length);
        Assert.Equal("Rules", dag.GetProperty("origin").GetString());
        Assert.Equal(2, dag.GetProperty("packages").GetArrayLength());
        Assert.Equal(0, detail.GetProperty("packages").GetArrayLength());
        Assert.Empty(
            dag.GetProperty("issues")
                .EnumerateArray()
                .Where(i => i.GetProperty("severity").GetString() == "Error")
        );

        var (status, body, _) = await _c.GetAsync(Alice, Path($"/{IdOf(detail)}"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(HashOf(detail), HashOf(body));
        Assert.Equal(HttpStatusCode.OK, (await _c.GetAsync(Alice, Path())).Status);
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.GetAsync(Alice, Path($"/{IdOf(detail)}/dag"))).Status
        );
    }

    [Fact]
    public async Task Budget_and_source_validation_reject_bad_requests()
    {
        var zero = await _c.PostAsync(Alice, Path(), Body(GoodPlan, budget: 0m));
        Assert.Equal(HttpStatusCode.BadRequest, zero.Status);

        var draftPlan = GoodPlan.Replace("approved", "draft");
        var rejected = await _c.PostAsync(Alice, Path(), Body(draftPlan));
        Assert.Equal((HttpStatusCode)422, rejected.Status);

        var traversal = await _c.PostAsync(
            Alice,
            Path(),
            new
            {
                source = "repo",
                planPath = "../../etc/passwd",
                budgetUsd = 1m,
                maxRuns = 5,
            }
        );
        Assert.Equal((HttpStatusCode)422, traversal.Status);
    }

    [Fact]
    public async Task Creator_cannot_approve_but_another_member_can_with_the_exact_hash()
    {
        var detail = await CreateAsync();
        var id = IdOf(detail);
        var hash = HashOf(detail);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _c.PostAsync(Alice, Path($"/{id}/approve"), new { expectedHash = hash })).Status
        );
        var wrong = new string('0', 64);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _c.PostAsync(Bob, Path($"/{id}/approve"), new { expectedHash = wrong })).Status
        );

        var (status, approved, _) = await _c.PostAsync(
            Bob,
            Path($"/{id}/approve"),
            new { expectedHash = hash }
        );
        Assert.Equal(HttpStatusCode.OK, status);
        var run = approved.GetProperty("run");
        Assert.Equal("Approved", run.GetProperty("state").GetString());
        Assert.Equal(hash, run.GetProperty("approvedSnapshotHash").GetString());
        Assert.Equal(2, approved.GetProperty("packages").GetArrayLength());
        Assert.All(
            approved.GetProperty("packages").EnumerateArray(),
            p => Assert.Equal("Pending", p.GetProperty("state").GetString())
        );

        // Đã duyệt: không duyệt lại, không sửa DAG.
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _c.PostAsync(Bob, Path($"/{id}/approve"), new { expectedHash = hash })).Status
        );
        var package = approved.GetProperty("dag").GetProperty("packages")[0];
        var edit = await _c.PutAsync(
            Alice,
            Path($"/{id}/dag"),
            new { expectedVersion = 1, packages = new[] { package } }
        );
        Assert.Equal(HttpStatusCode.Conflict, edit.Status);
    }

    [Fact]
    public async Task A_dag_with_blocking_issues_cannot_be_approved()
    {
        var detail = await CreateAsync(BadPlan, "902-bad");
        Assert.NotEmpty(
            detail
                .GetProperty("dag")
                .GetProperty("issues")
                .EnumerateArray()
                .Where(i => i.GetProperty("severity").GetString() == "Error")
        );
        var (status, _, _) = await _c.PostAsync(
            Bob,
            Path($"/{IdOf(detail)}/approve"),
            new { expectedHash = HashOf(detail) }
        );
        Assert.Equal(HttpStatusCode.Conflict, status);
    }

    [Fact]
    public async Task Editing_the_dag_creates_a_new_version_and_invalidates_the_old_hash()
    {
        var detail = await CreateAsync();
        var id = IdOf(detail);
        var oldHash = HashOf(detail);
        var packages = detail.GetProperty("dag").GetProperty("packages").EnumerateArray().ToList();
        var edited = JsonSerializer.Deserialize<Dictionary<string, object?>>(
            packages[1].GetRawText()
        )!;
        edited["title"] = "Edited title";
        var (status, updated, _) = await _c.PutAsync(
            Alice,
            Path($"/{id}/dag"),
            new
            {
                expectedVersion = 1,
                packages = new object[]
                {
                    JsonSerializer.Deserialize<JsonElement>(packages[0].GetRawText()),
                    edited,
                },
            }
        );
        Assert.True(status == HttpStatusCode.OK, $"{status}: {updated}");
        Assert.Equal(2, updated.GetProperty("run").GetProperty("dagVersion").GetInt32());
        Assert.Equal("Human", updated.GetProperty("dag").GetProperty("origin").GetString());
        Assert.NotEqual(oldHash, HashOf(updated));

        // Phiên bản cũ vẫn xem được; duyệt bằng hash cũ bị từ chối; sai phiên bản kỳ vọng bị từ chối.
        var (oldStatus, old, _) = await _c.GetAsync(Alice, Path($"/{id}?dagVersion=1"));
        Assert.Equal(HttpStatusCode.OK, oldStatus);
        Assert.Equal(oldHash, HashOf(old));
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _c.PostAsync(Bob, Path($"/{id}/approve"), new { expectedHash = oldHash })).Status
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await _c.PutAsync(
                    Alice,
                    Path($"/{id}/dag"),
                    new { expectedVersion = 1, packages = new[] { packages[0] } }
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await _c.PostAsync(
                    Bob,
                    Path($"/{id}/approve"),
                    new { expectedHash = HashOf(updated) }
                )
            ).Status
        );
    }

    [Fact]
    public async Task Role_scope_and_tenant_checks_apply()
    {
        var detail = await CreateAsync();
        var id = IdOf(detail);

        // Tenant khác: project không tồn tại với họ.
        Assert.Equal(HttpStatusCode.NotFound, (await _c.GetAsync(Mallory, Path($"/{id}"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await _c.GetAsync(Mallory, Path())).Status);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.PostAsync(Mallory, Path(), Body(GoodPlan))).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await _c.PostAsync(
                    Mallory,
                    Path($"/{id}/approve"),
                    new { expectedHash = HashOf(detail) }
                )
            ).Status
        );

        // Cùng tenant nhưng không phải thành viên project: không thấy.
        Assert.Equal(HttpStatusCode.NotFound, (await _c.GetAsync(Dave, Path($"/{id}"))).Status);

        // Người xem (Viewer) đọc được nhưng không tạo hay duyệt được.
        await _c.AddMemberAsync(Alice, _project, Carol, "Viewer");
        Assert.Equal(HttpStatusCode.OK, (await _c.GetAsync(Carol, Path($"/{id}"))).Status);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _c.PostAsync(Carol, Path(), Body(GoodPlan))).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await _c.PostAsync(
                    Carol,
                    Path($"/{id}/approve"),
                    new { expectedHash = HashOf(detail) }
                )
            ).Status
        );

        using var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Path())).StatusCode);
    }

    [Fact]
    public async Task Create_and_approve_write_events_audit_and_never_start_a_run()
    {
        var detail = await CreateAsync();
        var id = IdOf(detail);
        await _c.PostAsync(Bob, Path($"/{id}/approve"), new { expectedHash = HashOf(detail) });

        using var scope = _factory.Services.CreateScope();
        var tenantAccessor =
            scope.ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>();
        tenantAccessor.SetTenant(TenantA);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var events = await db
            .PlanRunEvents.Where(e => e.PlanRunId == id)
            .OrderBy(e => e.Sequence)
            .ToListAsync();
        Assert.Equal(["plan.created", "plan.approved"], events.Select(e => e.Kind));
        Assert.Equal([1L, 2L], events.Select(e => e.Sequence));
        Assert.Empty(await db.AgentRuns.ToListAsync());
        Assert.Equal(PlanRunState.Approved, (await db.PlanRuns.SingleAsync(r => r.Id == id)).State);
    }

    [Fact]
    public void Service_is_registered()
    {
        using var scope = _factory.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IPlanRunService>());
    }

    [Fact]
    public async Task Exported_packages_load_with_the_file_based_loader_and_import_back_stably()
    {
        var detail = await CreateAsync();
        var id = IdOf(detail);
        var (status, files, _) = await _c.GetAsync(Alice, Path($"/{id}/packages/export"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2, files.GetArrayLength());

        // Đường file-based cũ đọc lại được, không lỗi định dạng, cùng DAG.
        var dir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "plan55-export-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var f in files.EnumerateArray())
                File.WriteAllText(
                    System.IO.Path.Combine(dir, f.GetProperty("name").GetString()!),
                    f.GetProperty("content").GetString()
                );
            var load = Hrm.Application.Features.Dispatch.WorkPackageLoader.LoadDirectory(
                dir,
                "901-demo"
            );
            Assert.True(load.Ok, string.Join("; ", load.Issues));
            Assert.Equal(
                detail
                    .GetProperty("dag")
                    .GetProperty("packages")
                    .EnumerateArray()
                    .Select(p => p.GetProperty("id").GetString())
                    .Order(),
                load.Packages.Select(p => p.Id).Order()
            );
        }
        finally
        {
            Directory.Delete(dir, true);
        }

        // Nhập lại đúng tệp đã xuất: phiên bản mới có cùng hash và xuất ra cùng nội dung.
        var (importStatus, imported, _) = await _c.PostAsync(
            Alice,
            Path($"/{id}/packages/import"),
            new { expectedVersion = 1, files }
        );
        Assert.True(importStatus == HttpStatusCode.OK, $"{importStatus}: {imported}");
        Assert.Equal(2, imported.GetProperty("run").GetProperty("dagVersion").GetInt32());
        Assert.Equal(
            detail.GetProperty("dag").GetProperty("packages").GetRawText(),
            imported.GetProperty("dag").GetProperty("packages").GetRawText()
        );
        Assert.Equal(HashOf(detail), HashOf(imported));
        var (_, again, _) = await _c.GetAsync(Alice, Path($"/{id}/packages/export"));
        Assert.Equal(files.GetRawText(), again.GetRawText());
    }

    [Fact]
    public async Task Import_rejects_malformed_files_and_stale_versions()
    {
        var detail = await CreateAsync();
        var id = IdOf(detail);
        var bad = await _c.PostAsync(
            Alice,
            Path($"/{id}/packages/import"),
            new
            {
                expectedVersion = 1,
                files = new[] { new { name = "x.md", content = "no front matter" } },
            }
        );
        Assert.Equal((HttpStatusCode)422, bad.Status);
        var (_, files, _) = await _c.GetAsync(Alice, Path($"/{id}/packages/export"));
        var stale = await _c.PostAsync(
            Alice,
            Path($"/{id}/packages/import"),
            new { expectedVersion = 9, files }
        );
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(Mallory, Path($"/{id}/packages/export"))).Status
        );
    }
}
