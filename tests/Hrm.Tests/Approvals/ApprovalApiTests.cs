using System.Net;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Approvals;

public sealed class ApprovalApiTests : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyApiFactory _factory;
    private readonly TenancyClient _client;

    public ApprovalApiTests(TenancyApiFactory factory)
    {
        _factory = factory;
        _client = new TenancyClient(factory);
    }

    private async Task<(Guid WorkId, string Hash)> PendingAsync()
    {
        var project = await _client.CreateProjectAsync(
            Alice,
            "Review-" + Guid.NewGuid().ToString("N")
        );
        await _client.AddMemberAsync(Alice, project, Bob, "Maintainer");
        await _client.AddMemberAsync(Alice, project, Dave, "Viewer");
        var id = await _client.CreateWorkRequestAsync(Alice, project);
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, "worker");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = await db.WorkRequests.SingleAsync(w => w.Id == id);
        work.MarkRunning();
        var approvals = scope.ServiceProvider.GetRequiredService<IApprovalService>();
        await approvals.RequestPlanAsync(work, "reviewed plan", default);
        var approval = (await approvals.GetLatestAsync(id, default))!;
        return (id, approval.SnapshotHash);
    }

    [Theory]
    [InlineData("approve", "Approved", "Queued")]
    [InlineData("reject", "Rejected", "Cancelled")]
    public async Task DecisionChecksSnapshotAndIndependentApprover_AndIsIdempotent(
        string action,
        string decision,
        string status
    )
    {
        var (id, hash) = await PendingAsync();
        var route = $"/api/work-requests/{id}/{action}";
        var body = new { expectedHash = hash, reason = "review complete" };
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _client.PostAsync(Alice, route, body)).Status
        );
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsync(Dave, route, body)).Status);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _client.PostAsync(Bob, route, new { expectedHash = new string('0', 64) })).Status
        );

        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync(Bob, route, body)).Status);
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync(Bob, route, body)).Status);
        var (getStatus, approval, _) = await _client.GetAsync(
            Bob,
            $"/api/work-requests/{id}/approval"
        );
        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.Equal(decision, approval.GetProperty("decision").GetString());
        Assert.Equal(hash, approval.GetProperty("snapshotHash").GetString());
        var (_, work, _) = await _client.GetAsync(Alice, $"/api/work-requests/{id}");
        Assert.Equal(status, work.GetProperty("status").GetString());

        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, "reader");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(
            1,
            await db.AuditEntries.CountAsync(a =>
                a.TargetId == id.ToString("D")
                && a.Action == "approval." + decision.ToLowerInvariant()
            )
        );
    }

    [Fact]
    public async Task OtherTenantCannotReadOrDecidePendingSnapshot_EvenWithCorrectHash()
    {
        var (id, hash) = await PendingAsync();
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _client.GetAsync(Mallory, $"/api/work-requests/{id}/approval")).Status
        );
        foreach (var action in new[] { "approve", "reject" })
            Assert.Equal(
                HttpStatusCode.NotFound,
                (
                    await _client.PostAsync(
                        Mallory,
                        $"/api/work-requests/{id}/{action}",
                        new { expectedHash = hash }
                    )
                ).Status
            );
        var (_, approval, _) = await _client.GetAsync(Alice, $"/api/work-requests/{id}/approval");
        Assert.Equal("Pending", approval.GetProperty("decision").GetString());
    }
}
