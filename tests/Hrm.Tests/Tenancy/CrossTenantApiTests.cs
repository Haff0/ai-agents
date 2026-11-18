using System.Net;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Tenancy;

/// <summary>
/// Plan 015 phase 2: tenant A không đọc/sửa/huỷ được dữ liệu tenant B qua MỌI endpoint
/// (kể cả đoán đúng id → 404, không lộ sự tồn tại).
/// </summary>
public sealed class CrossTenantApiTests : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyApiFactory _factory;
    private readonly TenancyClient _c;

    public CrossTenantApiTests(TenancyApiFactory factory)
    {
        _factory = factory;
        _c = new TenancyClient(factory);
    }

    /// <summary>Mọi endpoint nghiệp vụ của API. Thêm endpoint mới mà chưa có kiểm thử cô lập → test này đỏ.</summary>
    private static readonly string[] CoveredEndpoints =
    {
        // Công cụ vận hành DLQ (plan 013): DeadLetterAdminHandler lọc theo tenant của người gọi;
        // kiểm thử cô lập ở DeadLetterAdminTests.Tenant_*.
        "DELETE api/admin/dlq/{messageId}",
        // Thông báo gửi ra ngoài (plan 020): cô lập tenant/project kiểm chứng ở Notifications/NotificationApiTests
        // (Tenant_khac_khong_thay_khong_xoa_duoc_..., Vai_tro_trong_project_...).
        "DELETE api/notification-subscriptions/{id:guid}",
        "DELETE api/projects/{id:guid}/members/{subjectId}",
        // Dự báo/cảnh báo/chính sách chi phí (plan 058): cô lập tenant, vai trò và vòng đời kiểm chứng ở CostForecastApiTests.
        "GET api/projects/{projectId:guid}/cost/brakes",
        "GET api/projects/{projectId:guid}/cost/alerts",
        "GET api/projects/{projectId:guid}/cost/forecast",
        "GET api/projects/{projectId:guid}/cost/policy",
        "POST api/projects/{projectId:guid}/cost/brakes/{brakeId:guid}/release",
        "POST api/projects/{projectId:guid}/cost/alerts/{alertId:guid}/acknowledge",
        "POST api/projects/{projectId:guid}/cost/alerts/{alertId:guid}/resolve",
        "POST api/projects/{projectId:guid}/cost/alerts/{alertId:guid}/snooze",
        "PUT api/projects/{projectId:guid}/cost/policy",
        "GET api/admin/dlq",
        "GET api/audit",
        "GET api/index",
        "GET api/index/state",
        "GET api/index/{id:guid}",
        "GET api/notification-subscriptions",
        "GET api/notification-subscriptions/{id:guid}",
        "GET api/notification-subscriptions/{id:guid}/deliveries",
        // Plan033 ScheduleApiTests cover every schedule route; templates are static authenticated data.
        "GET api/schedules",
        "GET api/schedules/templates",
        "GET api/schedules/{id:guid}",
        "POST api/schedules",
        "PATCH api/schedules/{id:guid}",
        "DELETE api/schedules/{id:guid}",
        "POST api/schedules/{id:guid}/run-now",
        "GET api/schedules/{id:guid}/runs",
        "GET api/projects",
        "GET api/projects/{projectId:guid}/index",
        "GET api/projects/{projectId:guid}/index/state",
        "GET api/projects/{projectId:guid}/index/{id:guid}",
        "GET api/projects/{id:guid}",
        "GET api/projects/{id:guid}/members",
        // Plan 055 PlanRunApiTests cover tenant/project/role isolation, creator-cannot-approve and exact-hash decisions.
        "GET api/projects/{projectId:guid}/plan-runs",
        "POST api/projects/{projectId:guid}/plan-runs",
        "GET api/projects/{projectId:guid}/plan-runs/{id:guid}",
        "GET api/projects/{projectId:guid}/plan-runs/{id:guid}/dag",
        "PUT api/projects/{projectId:guid}/plan-runs/{id:guid}/dag",
        "POST api/projects/{projectId:guid}/plan-runs/{id:guid}/approve",
        "POST api/projects/{projectId:guid}/plan-runs/{id:guid}/reject",
        "GET api/projects/{projectId:guid}/plan-runs/{id:guid}/events",
        "GET api/projects/{projectId:guid}/plan-runs/{id:guid}/packages/export",
        "POST api/projects/{projectId:guid}/plan-runs/{id:guid}/packages/import",
        "POST api/projects/{projectId:guid}/plan-runs/{id:guid}/pause",
        "POST api/projects/{projectId:guid}/plan-runs/{id:guid}/resume",
        "POST api/projects/{projectId:guid}/plan-runs/{id:guid}/cancel",
        "POST api/projects/{projectId:guid}/plan-runs/{id:guid}/replan",
        "POST api/projects/{projectId:guid}/plan-runs/{id:guid}/packages/{packageId}/retry",
        "POST api/projects/{projectId:guid}/plan-runs/{id:guid}/packages/{packageId}/skip",
        // Plan031: MemoryApiTests cover tenant/project isolation and owner-only approval/edit.
        "GET api/projects/{id:guid}/memory",
        // Plan032 PreviewApiTests verify creator/project/tenant isolation on all preview routes.
        "POST api/work-requests/preview",
        "POST api/projects/{projectId:guid}/work-requests/preview",
        "GET api/work-requests/previews/{previewId:guid}",
        "GET api/projects/{projectId:guid}/work-requests/previews/{previewId:guid}",
        "GET api/projects/{id:guid}/memory/{noteId:guid}",
        "POST api/projects/{id:guid}/memory",
        "PATCH api/projects/{id:guid}/memory/{noteId:guid}",
        "POST api/projects/{id:guid}/memory/{noteId:guid}/approve",
        "GET api/projects/{projectId:guid}/work-requests",
        "GET api/projects/{projectId:guid}/work-requests/{id:guid}",
        "GET api/projects/{projectId:guid}/work-requests/{id:guid}/events",
        "GET api/projects/{projectId:guid}/work-requests/{id:guid}/result",
        // Plan 030: RunDiagnosticsApiTests cover tenant/project/run identity for paging, SSE and downloads.
        "GET api/projects/{projectId:guid}/work-requests/{id:guid}/runs/{runId:guid}/transcript",
        "GET api/projects/{projectId:guid}/work-requests/{id:guid}/runs/{runId:guid}/artifacts",
        "GET api/projects/{projectId:guid}/work-requests/{id:guid}/runs/{runId:guid}/artifacts/{name}",
        "GET api/work-requests/{id:guid}/runs/{runId:guid}/transcript",
        "GET api/work-requests/{id:guid}/runs/{runId:guid}/artifacts",
        "GET api/work-requests/{id:guid}/runs/{runId:guid}/artifacts/{name}",
        "GET api/reports/cost",
        "GET api/routing/report",
        // Public build metadata only; no tenant data (VersionEndpointTests).
        "GET api/version",
        "GET api/work-requests",
        "GET api/work-requests/{id:guid}",
        "GET api/work-requests/{id:guid}/approval",
        // Plan009 DispatchReportStoreTests cover tenant/project isolation, anonymous 401 and the safe projection.
        "GET api/work-requests/{id:guid}/dispatch-report",
        "GET api/projects/{projectId:guid}/work-requests/{id:guid}/dispatch-report",
        // Plan036 ReviewApiTests cover tenant, scope, role and independent exact-hash decisions.
        "GET api/work-requests/{id:guid}/review-rounds",
        "GET api/work-requests/{id:guid}/review-rounds/{roundId:guid}",
        "POST api/work-requests/{id:guid}/review-rounds/{roundId:guid}/approve",
        "POST api/work-requests/{id:guid}/review-rounds/{roundId:guid}/reject",
        "POST api/work-requests/{id:guid}/review-rounds/{roundId:guid}/cancel",
        "GET api/work-requests/{id:guid}/events",
        "GET api/work-requests/{id:guid}/result",
        "POST api/admin/dlq/replay",
        "POST api/admin/dlq/{messageId}/replay",
        "POST api/code-search/query",
        "POST api/index",
        "POST api/projects/{projectId:guid}/index",
        "POST api/notification-subscriptions",
        "POST api/notification-subscriptions/{id:guid}/deliveries/{deliveryId:guid}/redeliver",
        "POST api/projects",
        "POST api/projects/{id:guid}/members",
        "POST api/projects/{projectId:guid}/work-requests",
        "POST api/projects/{projectId:guid}/work-requests/{id:guid}/cancel",
        "POST api/projects/{projectId:guid}/work-requests/{id:guid}/retry",
        // Signed anonymous intake returns no tenant data; IssueWebhookApiTests covers signatures, bindings and isolation.
        "POST api/webhooks/github-issues/{connection?}",
        "POST api/webhooks/jira-issues/{connection?}",
        "POST api/work-requests",
        "POST api/work-requests/{id:guid}/approve",
        "POST api/work-requests/{id:guid}/reject",
        "POST api/work-requests/{id:guid}/cancel",
        "POST api/work-requests/{id:guid}/budget-approval",
        "POST api/work-requests/{id:guid}/retry",
        "PUT api/projects/{id:guid}",
    };

    [Fact]
    public void EveryApiEndpointIsListedForIsolationCoverage()
    {
        var data = _factory.Services.GetRequiredService<EndpointDataSource>();
        var actual = data
            .Endpoints.OfType<RouteEndpoint>()
            .Where(e =>
                e.RoutePattern.RawText?.StartsWith("api/", StringComparison.Ordinal) == true
            )
            .SelectMany(e =>
                (
                    e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? new List<string>()
                ).Select(m => $"{m} {e.RoutePattern.RawText}")
            )
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(CoveredEndpoints.OrderBy(x => x, StringComparer.Ordinal).ToList(), actual);
    }

    [Fact]
    public async Task TenantBCannotTouchTenantAData_OnAnyEndpoint()
    {
        // Tenant A dựng dữ liệu.
        var project = await _c.CreateProjectAsync(
            Alice,
            "Billing",
            repoUrl: "https://example.com/a.git"
        );
        var wr = await _c.CreateWorkRequestAsync(
            Alice,
            project,
            "secret-a",
            idempotencyKey: "shared-key"
        );
        await _c.AddMemberAsync(Alice, project, Bob, "Maintainer");

        // Mallory (tenant B) thử mọi đường.
        var attempts = new List<(string Name, HttpStatusCode Status)>();
        async Task Try(
            string name,
            Task<(
                HttpStatusCode Status,
                System.Text.Json.JsonElement Body,
                HttpResponseMessage Response
            )> call
        ) => attempts.Add((name, (await call).Status));

        await Try("get project", _c.GetAsync(Mallory, $"/api/projects/{project}"));
        await Try(
            "put project",
            _c.PutAsync(Mallory, $"/api/projects/{project}", new { name = "pwned" })
        );
        await Try("list members", _c.GetAsync(Mallory, $"/api/projects/{project}/members"));
        await Try(
            "add member",
            _c.PostAsync(
                Mallory,
                $"/api/projects/{project}/members",
                new { subjectId = Mallory, role = "Owner" }
            )
        );
        await Try(
            "remove member",
            _c.DeleteAsync(Mallory, $"/api/projects/{project}/members/{Alice}")
        );
        await Try("get wr", _c.GetAsync(Mallory, $"/api/work-requests/{wr}"));
        await Try("get approval", _c.GetAsync(Mallory, $"/api/work-requests/{wr}/approval"));
        await Try(
            "approve wr",
            _c.PostAsync(
                Mallory,
                $"/api/work-requests/{wr}/approve",
                new { expectedHash = new string('a', 64) }
            )
        );
        await Try(
            "reject wr",
            _c.PostAsync(
                Mallory,
                $"/api/work-requests/{wr}/reject",
                new { expectedHash = new string('a', 64) }
            )
        );
        await Try("get wr result", _c.GetAsync(Mallory, $"/api/work-requests/{wr}/result"));
        await Try(
            "get cross-tenant cost",
            _c.GetAsync(Mallory, $"/api/reports/cost?workRequestId={wr}")
        );
        await Try(
            "approve cross-tenant budget",
            _c.PostAsync(
                Mallory,
                $"/api/work-requests/{wr}/budget-approval",
                new { reason = "cross-tenant" }
            )
        );
        await Try("get wr events", _c.GetAsync(Mallory, $"/api/work-requests/{wr}/events"));
        await Try("cancel wr", _c.PostAsync(Mallory, $"/api/work-requests/{wr}/cancel"));
        await Try("retry wr", _c.PostAsync(Mallory, $"/api/work-requests/{wr}/retry"));
        await Try(
            "get wr via project route",
            _c.GetAsync(Mallory, $"/api/projects/{project}/work-requests/{wr}")
        );
        await Try(
            "list via project route",
            _c.GetAsync(Mallory, $"/api/projects/{project}/work-requests")
        );
        await Try(
            "create via project route",
            _c.PostAsync(
                Mallory,
                $"/api/projects/{project}/work-requests",
                new { title = "x", description = "d" }
            )
        );
        await Try(
            "create via header",
            _c.PostAsync(
                Mallory,
                "/api/work-requests",
                new { title = "x", description = "d" },
                ("X-Project-Id", project.ToString())
            )
        );
        await Try(
            "code search via header",
            _c.PostAsync(
                Mallory,
                "/api/code-search/query",
                new { query = "q" },
                ("X-Project-Id", project.ToString())
            )
        );

        foreach (var (name, status) in attempts)
            Assert.True(
                status == HttpStatusCode.NotFound,
                $"{name} => {(int)status}, expected 404"
            );

        // Danh sách của B không chứa dữ liệu của A.
        var (listStatus, list, _) = await _c.GetAsync(Mallory, "/api/work-requests");
        Assert.Equal(HttpStatusCode.OK, listStatus);
        Assert.DoesNotContain(
            list.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("id").GetGuid() == wr
        );
        var (_, projects, _) = await _c.GetAsync(Mallory, "/api/projects");
        Assert.DoesNotContain(
            projects.EnumerateArray(),
            p => p.GetProperty("id").GetGuid() == project
        );

        // Dữ liệu của A nguyên vẹn.
        var (status1, body1, _) = await _c.GetAsync(Alice, $"/api/work-requests/{wr}");
        Assert.Equal(HttpStatusCode.OK, status1);
        Assert.Equal("Queued", body1.GetProperty("status").GetString());
        Assert.Equal("secret-a", body1.GetProperty("title").GetString());
        var (_, p1, _) = await _c.GetAsync(Alice, $"/api/projects/{project}");
        Assert.Equal("Billing", p1.GetProperty("name").GetString());
        var (_, members, _) = await _c.GetAsync(Alice, $"/api/projects/{project}/members");
        Assert.DoesNotContain(
            members.EnumerateArray(),
            m => m.GetProperty("subjectId").GetString() == Mallory
        );
    }

    [Fact]
    public async Task RoutingReport_AggregatesOnlyTheCallersTenant()
    {
        // Ghi 2 quyết định routing cho tenant A (như Worker làm khi chạy request của A).
        using (var scope = _factory.Services.CreateScope())
        {
            var ctx =
                scope.ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Tenancy.ITenantContextAccessor>();
            ctx.SetTenant(TenantA, "worker");
            var log =
                scope.ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Routing.IRoutingDecisionLog>();
            for (var i = 0; i < 2; i++)
                await log.AddAsync(
                    Hrm.Domain.Tasks.RoutingDecisionLog.Start(
                        Guid.NewGuid(),
                        Guid.NewGuid(),
                        0,
                        "T2",
                        "Triage",
                        "claude",
                        "m",
                        new[] { "r" },
                        5,
                        tenantId: TenantA
                    ),
                    default
                );
        }

        var (st, a, _) = await _c.GetAsync(Alice, "/api/routing/report?days=1");
        Assert.Equal(HttpStatusCode.OK, st);
        Assert.Equal(2, a.GetProperty("pendingRuns").GetInt32());

        var (_, b, _) = await _c.GetAsync(Mallory, "/api/routing/report?days=1");
        Assert.Equal(0, b.GetProperty("pendingRuns").GetInt32());
        Assert.Equal(0, b.GetProperty("episodes").GetInt32());

        var (_, legacy, _) = await _c.GetAsync(Legacy, "/api/routing/report?days=1");
        Assert.Equal(0, legacy.GetProperty("pendingRuns").GetInt32());
    }

    [Fact]
    public async Task IdempotencyKeyIsScopedPerTenant()
    {
        var a = await _c.CreateWorkRequestAsync(Alice, title: "a", idempotencyKey: "same");
        var b = await _c.CreateWorkRequestAsync(Mallory, title: "b", idempotencyKey: "same");
        Assert.NotEqual(a, b);
        Assert.Equal(a, await _c.CreateWorkRequestAsync(Alice, title: "a", idempotencyKey: "same"));
        Assert.Equal(
            b,
            await _c.CreateWorkRequestAsync(Mallory, title: "b", idempotencyKey: "same")
        );
    }

    [Fact]
    public async Task DefaultProjectsAreSeparatePerTenant()
    {
        var a = await _c.CreateWorkRequestAsync(Alice, title: "a-default");
        var b = await _c.CreateWorkRequestAsync(Mallory, title: "b-default");
        var legacy = await _c.CreateWorkRequestAsync(Legacy, title: "legacy-default");

        var (_, ga, _) = await _c.GetAsync(Alice, $"/api/work-requests/{a}");
        var (_, gb, _) = await _c.GetAsync(Mallory, $"/api/work-requests/{b}");
        var (_, gl, _) = await _c.GetAsync(Legacy, $"/api/work-requests/{legacy}");
        var projects = new[] { ga, gb, gl }
            .Select(x => x.GetProperty("projectId").GetGuid())
            .ToList();
        Assert.Equal(3, projects.Distinct().Count());
        Assert.Equal(Hrm.Domain.Tenancy.DefaultIds.ProjectId, projects[2]); // client cũ → tenant/project mặc định

        // Chéo nhau đều 404.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(Mallory, $"/api/work-requests/{a}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(Legacy, $"/api/work-requests/{a}")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _c.GetAsync(Alice, $"/api/work-requests/{legacy}")).Status
        );
    }

    [Fact]
    public async Task CodeSearchCollectionIsNamespacedPerTenantProject_AndCannotBeRedirected()
    {
        var project = await _c.CreateProjectAsync(Alice, "Search");
        var (status, _, _) = await _c.PostAsync(
            Alice,
            "/api/code-search/query",
            new { query = "q", collectionName = "csharp_code" },
            ("X-Project-Id", project.ToString())
        );
        Assert.Equal(HttpStatusCode.OK, status);

        var seen = _factory.Search.Queries.Last();
        Assert.Equal($"csharp_code__{TenantA:N}__{project:N}", seen.CollectionName);

        // Project mặc định giữ tên cũ (dữ liệu đã lập chỉ mục trước plan 015 vẫn dùng được).
        var (_, _, _) = await _c.PostAsync(Legacy, "/api/code-search/query", new { query = "q" });
        Assert.Equal("csharp_code", _factory.Search.Queries.Last().CollectionName);

        // Không thể gửi tên collection chứa ký tự lạ để thoát khỏi namespace.
        var (bad, _, _) = await _c.PostAsync(
            Alice,
            "/api/code-search/query",
            new { query = "q", collectionName = "csharp_code__x/../y" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, bad);
    }
}
