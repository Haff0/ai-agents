using System.Net;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Plans;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 1: retention chỉ dọn PlanRun đã kết thúc và đủ cũ, cùng con của nó.</summary>
public sealed class PlanRunRetentionTests : IAsyncLifetime
{
    private const string Plan = """
        # P
        - **Trạng thái:** approved

        ### Phase 1 — A
        - **Việc:** a
        - **File/Project đụng tới:** `Hrm.Domain/A/*`
        - **Kiểm chứng:** t
        - **Độ phức tạp ước tính:** 2
        """;

    private readonly TenancyApiFactory _factory = new();
    private TenancyClient _c = null!;
    private Guid _project;

    public async Task InitializeAsync()
    {
        _c = new TenancyClient(_factory);
        _project = await _c.CreateProjectAsync(Alice, "Retention");
        await _c.AddMemberAsync(Alice, _project, Bob, "Maintainer");
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<Guid> CreateAsync(string planId)
    {
        var (status, body, _) = await _c.PostAsync(
            Alice,
            $"/api/projects/{_project}/plan-runs",
            new
            {
                source = "content",
                planId,
                content = Plan,
                budgetUsd = 5m,
                maxRuns = 10,
            }
        );
        Assert.Equal(HttpStatusCode.Created, status);
        return body.GetProperty("run").GetProperty("id").GetGuid();
    }

    private async Task<int> PurgeAsync(bool dry, DateTime now)
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var target = new PlanRunRetentionTarget(
            scope.ServiceProvider.GetRequiredService<AppDbContext>()
        );
        return await target.PurgeAsync(
            new RetentionContext(now, new RetentionOptions { Enabled = true }, dry),
            default
        );
    }

    private async Task<int> CountAsync()
    {
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.PlanRuns.CountAsync()
            + await db.PlanRunDags.CountAsync()
            + await db.PlanRunEvents.CountAsync();
    }

    [Fact]
    public async Task Only_finished_and_old_plan_runs_are_deleted_with_their_children()
    {
        var live = await CreateAsync("931-live");
        var old = await CreateAsync("932-old");
        var recent = await CreateAsync("933-recent");
        await _c.PostAsync(Alice, $"/api/projects/{_project}/plan-runs/{old}/cancel");
        await _c.PostAsync(Alice, $"/api/projects/{_project}/plan-runs/{recent}/cancel");

        var oldRun = DateTime.UtcNow.AddDays(-400);
        using (var scope = _factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var run = await db.PlanRuns.SingleAsync(r => r.Id == old);
            db.Entry(run).Property(nameof(PlanRun.UpdatedUtc)).CurrentValue = oldRun;
            var liveRun = await db.PlanRuns.SingleAsync(r => r.Id == live);
            db.Entry(liveRun).Property(nameof(PlanRun.UpdatedUtc)).CurrentValue = oldRun; // còn sống thì không bao giờ dọn
            await db.SaveChangesAsync();
        }

        var before = await CountAsync();
        Assert.Equal(1, await PurgeAsync(dry: true, DateTime.UtcNow));
        Assert.Equal(before, await CountAsync()); // dry-run không xoá

        Assert.Equal(1, await PurgeAsync(dry: false, DateTime.UtcNow));
        Assert.True(await CountAsync() < before);
        var (liveStatus, _, _) = await _c.GetAsync(
            Alice,
            $"/api/projects/{_project}/plan-runs/{live}"
        );
        var (recentStatus, _, _) = await _c.GetAsync(
            Alice,
            $"/api/projects/{_project}/plan-runs/{recent}"
        );
        var (oldStatus, _, _) = await _c.GetAsync(
            Alice,
            $"/api/projects/{_project}/plan-runs/{old}"
        );
        Assert.Equal(HttpStatusCode.OK, liveStatus);
        Assert.Equal(HttpStatusCode.OK, recentStatus);
        Assert.Equal(HttpStatusCode.NotFound, oldStatus);
    }
}
