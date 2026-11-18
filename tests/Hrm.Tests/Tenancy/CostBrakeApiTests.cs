using System.Net;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Tenancy;

/// <summary>API xem và mở lại phanh chi phí: quyền Configure, lý do bắt buộc, tenant khác 404.</summary>
public sealed class CostBrakeApiTests : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyApiFactory _factory;
    private readonly TenancyClient _c;

    public CostBrakeApiTests(TenancyApiFactory factory)
    {
        _factory = factory;
        _c = new TenancyClient(factory);
    }

    [Fact]
    public async Task Owner_lists_and_releases_with_a_reason_and_release_is_audited_once()
    {
        var (project, brake) = await ArrangeAsync();
        var path = $"/api/projects/{project}/cost/brakes";

        var list = await _c.GetAsync(Alice, path);
        var noReason = await _c.PostAsync(Alice, $"{path}/{brake}/release", new { reason = "" });
        var released = await _c.PostAsync(
            Alice,
            $"{path}/{brake}/release",
            new { reason = "spend reviewed" }
        );
        var again = await _c.PostAsync(Alice, $"{path}/{brake}/release", new { reason = "twice" });
        var unknown = await _c.PostAsync(
            Alice,
            $"{path}/{Guid.NewGuid()}/release",
            new { reason = "x" }
        );

        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Equal(
            brake,
            Assert
                .Single(list.Body.GetProperty("items").EnumerateArray())
                .GetProperty("id")
                .GetGuid()
        );
        Assert.Equal(HttpStatusCode.BadRequest, noReason.Status);
        Assert.Equal("released", released.Body.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal("already_released", again.Body.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Equal(1, await CountAuditAsync("cost.brake.released"));
    }

    [Fact]
    public async Task Viewer_reads_but_cannot_release_and_other_tenant_gets_404()
    {
        var (project, brake) = await ArrangeAsync();
        await _c.AddMemberAsync(Alice, project, Bob, "Viewer");
        var path = $"/api/projects/{project}/cost/brakes";

        var viewerList = await _c.GetAsync(Bob, path);
        var viewerRelease = await _c.PostAsync(
            Bob,
            $"{path}/{brake}/release",
            new { reason = "no" }
        );
        var otherList = await _c.GetAsync(Mallory, path);
        var otherRelease = await _c.PostAsync(
            Mallory,
            $"{path}/{brake}/release",
            new { reason = "no" }
        );

        Assert.Equal(HttpStatusCode.OK, viewerList.Status);
        Assert.Equal(HttpStatusCode.Forbidden, viewerRelease.Status);
        Assert.Equal(HttpStatusCode.NotFound, otherList.Status);
        Assert.Equal(HttpStatusCode.NotFound, otherRelease.Status);
    }

    private async Task<int> CountAuditAsync(string action)
    {
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, "test");
        return await scope
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .AuditEntries.CountAsync(a => a.Action == action);
    }

    private async Task<(Guid Project, Guid Brake)> ArrangeAsync()
    {
        var project = await _c.CreateProjectAsync(
            Alice,
            "Brake " + Guid.NewGuid().ToString("N")[..8],
            repoUrl: "https://example.com/a.git"
        );
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, "test");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var brake = CostBrake.Trip(
            new(
                TenantA,
                project,
                RunTriggerSources.Chat,
                CostBrakeModes.Enforce,
                "anomaly:source_spend",
                null
            ),
            DateTime.UtcNow
        );
        db.CostBrakes.Add(brake);
        await db.SaveChangesAsync();
        return (project, brake.Id);
    }
}
