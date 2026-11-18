using System.Net;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Features.Dispatch;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Hrm.Tests.Candidates;
using Hrm.Tests.Retention;
using Hrm.Tests.Tenancy;
using Hrm.Tests.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Dispatch;

/// <summary>Plan 009 phase 3: báo cáo dispatch được lưu theo anchor WorkRequest và trả qua API cho DAG của dashboard.</summary>
[Collection("Retention")]
public sealed class DispatchReportStoreTests
{
    private const string Token = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";

    internal static DispatchReport Report(string plan = "009", string packageStatus = "Blocked") =>
        new(
            plan,
            "main",
            "https://example.com/r.git",
            DateTimeOffset.Parse("2026-10-23T08:00:00Z"),
            42.5,
            2,
            2,
            10,
            3,
            [
                Row("A", "Accepted", [], reason: null),
                Row("B", "Accepted", ["A"], reason: null),
                Row("C", packageStatus, ["A", "B"], reason: "waiting on " + Token),
            ],
            [
                ["A"],
                ["B"],
                ["C"],
            ],
            "integration/" + plan,
            ["A", "B"],
            [],
            false,
            "secret build log " + Token,
            false
        );

    private static PackageReportRow Row(
        string id,
        string status,
        string[] dependsOn,
        string? reason
    ) =>
        new(
            id,
            "Package " + id,
            "Backend",
            status,
            "T2",
            "claude",
            "sonnet",
            1,
            0,
            1,
            0,
            10,
            "ai/" + id,
            status == "Accepted" ? "merged" : "not-merged",
            reason,
            dependsOn,
            [],
            [new ReviewFinding("a.cs", 1, "major", "issue text " + Token)]
        );

    private static async Task SaveAsync(
        TenancyApiFactory factory,
        Guid tenant,
        Guid work,
        DispatchReport report,
        string status = "Incomplete"
    )
    {
        using var scope = factory.Services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider, tenant);
        await scope
            .ServiceProvider.GetRequiredService<IDispatchReportStore>()
            .SaveAsync(work, status, report, default);
    }

    [Fact]
    public async Task Api_returns_the_safe_dag_projection_only_to_readers_of_the_project()
    {
        await using var factory = new TenancyApiFactory();
        var client = new TenancyClient(factory);
        var project = await client.CreateProjectAsync(Alice, "Dispatch");
        var other = await client.CreateProjectAsync(Alice, "Other");
        var work = await client.CreateWorkRequestAsync(Alice, project);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(Alice, $"/api/v1/work-requests/{work}/dispatch-report")).Status
        );

        await SaveAsync(factory, TenantA, work, Report());

        var (status, body, _) = await client.GetAsync(
            Alice,
            $"/api/v1/work-requests/{work}/dispatch-report"
        );
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("009", body.GetProperty("planId").GetString());
        Assert.Equal("Incomplete", body.GetProperty("status").GetString());
        Assert.Equal(3, body.GetProperty("levels").GetArrayLength());
        var c = body.GetProperty("packages")
            .EnumerateArray()
            .Single(p => p.GetProperty("id").GetString() == "C");
        Assert.Equal("Blocked", c.GetProperty("status").GetString());
        Assert.Equal(
            ["A", "B"],
            c.GetProperty("dependsOn").EnumerateArray().Select(x => x.GetString())
        );
        Assert.Equal(1, c.GetProperty("findings").GetInt32());
        var raw = body.GetRawText();
        Assert.DoesNotContain(Token, raw); // lý do đã redact, log build và nội dung finding không được trả
        Assert.DoesNotContain("secret build log", raw);
        Assert.DoesNotContain("issue text", raw);

        Assert.Equal(
            HttpStatusCode.OK,
            (
                await client.GetAsync(
                    Alice,
                    $"/api/projects/{project}/work-requests/{work}/dispatch-report"
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await client.GetAsync(
                    Alice,
                    $"/api/projects/{other}/work-requests/{work}/dispatch-report"
                )
            ).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(Mallory, $"/api/work-requests/{work}/dispatch-report")).Status
        );
        using var anonymous = factory.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync($"/api/v1/work-requests/{work}/dispatch-report")).StatusCode
        );
    }

    [Fact]
    public async Task Save_creates_the_anchor_when_no_cli_ran_replaces_on_rerun_and_is_tenant_isolated()
    {
        await using var factory = new TenancyApiFactory();
        var run = Guid.NewGuid();
        await SaveAsync(factory, TenantA, run, Report(packageStatus: "Blocked"));
        await SaveAsync(factory, TenantA, run, Report(packageStatus: "Accepted"), "Completed");

        using (var scope = factory.Services.CreateScope())
        {
            CandidateTestRig.Tenant(scope.ServiceProvider, TenantA);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var anchor = await db.WorkRequests.SingleAsync(w => w.Id == run);
            Assert.Equal("Dispatch 009", anchor.Title);
            Assert.Equal(DefaultIds.ProjectIdFor(TenantA), anchor.ProjectId);
            var row = await db.DispatchReports.SingleAsync();
            Assert.Equal("Completed", row.Status);
            var info = await scope
                .ServiceProvider.GetRequiredService<IDispatchReportStore>()
                .GetAsync(run, default);
            Assert.All(info!.Packages, p => Assert.Equal("Accepted", p.Status));
        }

        using (var scope = factory.Services.CreateScope())
        {
            CandidateTestRig.Tenant(scope.ServiceProvider, TenantB);
            Assert.Null(
                await scope
                    .ServiceProvider.GetRequiredService<IDispatchReportStore>()
                    .GetAsync(run, default)
            );
            Assert.Empty(
                await scope
                    .ServiceProvider.GetRequiredService<AppDbContext>()
                    .DispatchReports.ToListAsync()
            );
        }
    }

    [Fact]
    public void Projection_counts_findings_and_redacts_reasons()
    {
        var info = DispatchReportProjection.ToInfo(
            Guid.NewGuid(),
            "Incomplete",
            Report(),
            t => "[redacted]",
            DateTime.UtcNow
        );
        var c = info.Packages.Single(p => p.Id == "C");
        Assert.Equal("[redacted]", c.Reason);
        Assert.Null(info.Packages.Single(p => p.Id == "A").Reason);
        Assert.Equal(1, c.Findings);
        Assert.Equal(["A", "B"], info.Merged);
    }

    [Fact]
    public async Task Dispatcher_stores_its_report_on_the_run_anchor_whatever_the_outcome()
    {
        using var dir = new TempDir();
        var origin = dir.Sub("origin");
        GitTestHelper.CreateRepo(origin);
        var rig = new CandidateTestRig();
        rig.Cli.Behavior = (request, ct) =>
            File.WriteAllTextAsync(
                Path.Combine(request.WorkDir, "src/a.cs"),
                "class A { int X; }\n",
                ct
            );
        await using var services = rig.Services(dir.Sub("cache"));
        using var scope = services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider);
        var packages = dir.Sub("packages");
        Directory.CreateDirectory(packages);
        await File.WriteAllTextAsync(
            Path.Combine(packages, "P.md"),
            Pkg.FrontMatter(id: "P", scopeBlock: "files_scope: [src/**]")
        );

        var result = await scope
            .ServiceProvider.GetRequiredService<PlanDispatcher>()
            .RunAsync(
                new("003", GitTestHelper.FileUrl(origin), "main", packages, Approved: true),
                default
            );

        using var verify = services.CreateScope();
        CandidateTestRig.Tenant(verify.ServiceProvider);
        var rows = await verify
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .DispatchReports.ToListAsync();
        Assert.True(
            rows.Count == 1,
            $"rows={rows.Count} status={result.Status} report={result.Report is not null} issues={string.Join("; ", result.Issues)}"
        );
        var row = rows[0];
        Assert.Equal(("003", result.Status.ToString()), (row.PlanId, row.Status));
        var info = await verify
            .ServiceProvider.GetRequiredService<IDispatchReportStore>()
            .GetAsync(row.WorkRequestId, default);
        Assert.Equal(result.Report!.Packages.Select(p => p.Id), info!.Packages.Select(p => p.Id));
        Assert.Equal(result.Report.Levels.Count, info.Levels.Count);
        Assert.Equal(row.WorkRequestId, info.WorkRequestId);
    }

    [Fact]
    public void Table_is_covered_by_row_level_security()
    {
        Assert.Contains(("DispatchReports", "TenantId"), RowLevelSecuritySql.Tables);
    }

    [Fact]
    public async Task Content_retention_removes_the_report_with_the_request_content()
    {
        var rig = new RetentionTestRig();
        var work = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        using (var db = rig.NewDb())
        {
            db.DispatchReports.Add(
                DispatchReportRecord.Create(
                    work.TenantId,
                    work.Id,
                    "009",
                    "Completed",
                    "{\"planId\":\"009\"}",
                    DateTime.UtcNow
                )
            );
            await db.SaveChangesAsync();
        }
        rig.AdvanceDays(181);
        await rig.NewCleaner(
                new RetentionOptions { CompletedRequestDays = 180, BatchPauseMilliseconds = 0 }
            )
            .RunOnceAsync(default);
        using (var db = rig.NewDb())
            Assert.Empty(await db.DispatchReports.ToListAsync());
    }
}
