using System.Net;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Reviews;
using Hrm.Tests.Retention;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Reviews;

public sealed class ReviewApiTests : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyApiFactory _factory;
    private readonly TenancyClient _client;

    public ReviewApiTests(TenancyApiFactory factory)
    {
        _factory = factory;
        _client = new(factory);
    }

    private async Task<(Guid Work, Guid Round, string Hash)> PendingAsync()
    {
        var project = await _client.CreateProjectAsync(Alice, "PR review " + Guid.NewGuid());
        await _client.AddMemberAsync(Alice, project, Bob, "Maintainer");
        await _client.AddMemberAsync(Alice, project, Dave, "Viewer");
        var id = await _client.CreateWorkRequestAsync(Alice, project);
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, "test");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = await db.WorkRequests.SingleAsync(w => w.Id == id);
        work.MarkRunning();
        work.MarkCompleted("Original PR");
        var round = ReviewRound.Create(
            TenantA,
            id,
            1,
            "ReviewFix",
            ReviewTestRig.Branch,
            new string('a', 40),
            "main",
            "[]",
            3,
            DateTime.UtcNow
        );
        round.Claim("worker", DateTime.UtcNow, TimeSpan.FromMinutes(2));
        round.Prepare("{\"patch\":\"new reviewed patch\"}", true, DateTime.UtcNow, 24);
        db.ReviewRounds.Add(round);
        await db.SaveChangesAsync();
        return (id, round.Id, round.SnapshotHash!);
    }

    [Theory]
    [InlineData("approve", "Ready")]
    [InlineData("reject", "Reporting")]
    public async Task Decisions_require_independent_project_role_and_exact_hash_without_requeuing_parent(
        string action,
        string state
    )
    {
        var (work, round, hash) = await PendingAsync();
        var path = $"/api/work-requests/{work}/review-rounds/{round}/{action}";
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _client.PostAsync(Alice, path, new { expectedHash = hash })).Status
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await _client.PostAsync(Dave, path, new { expectedHash = hash })).Status
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await _client.PostAsync(Bob, path, new { expectedHash = new string('0', 64) })).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await _client.PostAsync(Bob, path, new { expectedHash = hash })).Status
        );
        var detail = await _client.GetAsync(
            Bob,
            $"/api/work-requests/{work}/review-rounds/{round}"
        );
        Assert.Equal(state, detail.Body.GetProperty("state").GetString());
        Assert.Contains("new reviewed patch", detail.Body.GetProperty("snapshot").GetString());
        Assert.Equal(
            "Completed",
            (await _client.GetAsync(Alice, $"/api/work-requests/{work}"))
                .Body.GetProperty("status")
                .GetString()
        );
    }

    [Fact]
    public async Task Every_review_route_denies_other_tenant_even_with_correct_round_and_hash()
    {
        var (work, round, hash) = await PendingAsync();
        var root = $"/api/work-requests/{work}/review-rounds";
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(Mallory, root)).Status);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await _client.GetAsync(Mallory, root + "/" + round)).Status
        );
        foreach (var action in new[] { "approve", "reject", "cancel" })
            Assert.Equal(
                HttpStatusCode.NotFound,
                (
                    await _client.PostAsync(
                        Mallory,
                        root + "/" + round + "/" + action,
                        new { expectedHash = hash }
                    )
                ).Status
            );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await _client.PostAsync(
                    Legacy,
                    root + "/" + round + "/approve",
                    new { expectedHash = hash }
                )
            ).Status
        );
    }

    [Fact]
    public async Task Cancel_has_atomic_audit_and_result_and_terminal_SSE_expose_safe_round_metadata()
    {
        var (work, round, _) = await PendingAsync();
        var root = $"/api/work-requests/{work}";
        Assert.Equal(
            HttpStatusCode.OK,
            (await _client.PostAsync(Bob, root + $"/review-rounds/{round}/cancel", null)).Status
        );
        var result = await _client.GetAsync(Bob, root + "/result");
        Assert.Equal(
            "Cancelled",
            result.Body.GetProperty("reviewRounds")[0].GetProperty("outcome").GetString()
        );
        Assert.False(result.Body.GetProperty("reviewRounds")[0].TryGetProperty("snapshot", out _));
        using var http = _factory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, root + "/events");
        req.Headers.Add("X-Api-Key", KeyOf(Bob));
        using var response = await http.SendAsync(req);
        var events = await response.Content.ReadAsStringAsync();
        Assert.Contains("event: review", events);
        Assert.DoesNotContain("new reviewed patch", events);
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetTenant(TenantA);
        Assert.Single(
            await scope
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .AuditEntries.Where(a =>
                    a.TargetId == work.ToString("D") && a.Action == "review.cancelled"
                )
                .ToArrayAsync()
        );
    }

    [Fact]
    public async Task Approval_is_idempotent_and_expired_snapshot_cannot_be_approved()
    {
        var (work, round, hash) = await PendingAsync();
        var path = $"/api/work-requests/{work}/review-rounds/{round}/approve";
        Assert.Equal(
            HttpStatusCode.OK,
            (await _client.PostAsync(Bob, path, new { expectedHash = hash })).Status
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await _client.PostAsync(Bob, path, new { expectedHash = hash })).Status
        );
        using (var scope = _factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetTenant(TenantA);
            Assert.Single(
                await scope
                    .ServiceProvider.GetRequiredService<AppDbContext>()
                    .AuditEntries.Where(a =>
                        a.TargetId == work.ToString("D") && a.Action == "review.approved"
                    )
                    .ToArrayAsync()
            );
        }
        var expired = await PendingAsync();
        using (var scope = _factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetTenant(TenantA);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.ReviewRounds.SingleAsync(r => r.Id == expired.Round);
            db.Entry(row).Property(r => r.ApprovalExpiresUtc).CurrentValue =
                DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await _client.PostAsync(
                    Bob,
                    $"/api/work-requests/{expired.Work}/review-rounds/{expired.Round}/approve",
                    new { expectedHash = expired.Hash }
                )
            ).Status
        );
    }
}

[Collection("Retention")]
public sealed class ReviewRetentionTests
{
    [Fact]
    public async Task Retention_protects_active_round_parent_then_purges_completed_content_but_keeps_receipt_identity()
    {
        var rig = new RetentionTestRig();
        var work = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        Guid roundId;
        string hash;
        using (var db = rig.NewDb())
        {
            var round = ReviewRound.Create(
                work.TenantId,
                work.Id,
                1,
                "ReviewFix",
                ReviewTestRig.Branch,
                new string('a', 40),
                "main",
                "[{\"body\":\"private feedback\"}]",
                3,
                DateTime.UtcNow
            );
            roundId = round.Id;
            round.Claim("worker", DateTime.UtcNow, TimeSpan.FromMinutes(2));
            round.Prepare("{\"patch\":\"private reviewed diff\"}", true, DateTime.UtcNow, 24);
            hash = round.SnapshotHash!;
            db.ReviewRounds.Add(round);
            var receipt = ReviewReceipt.Create(
                work.TenantId,
                work.Id,
                round.Id,
                "comment:1",
                "comment",
                1,
                null,
                "alice",
                DateTime.UtcNow
            );
            receipt.Respond("private reply");
            receipt.MarkDelivered();
            db.ReviewReceipts.Add(receipt);
            await db.SaveChangesAsync();
        }
        rig.AdvanceDays(365);
        using (var cleanerDb = rig.NewDb())
            await rig.NewCleaner(db: cleanerDb).RunOnceAsync(default);
        using (var db = rig.NewDb())
        {
            Assert.Null((await db.WorkRequests.SingleAsync()).PurgedAt);
            Assert.All(await db.AgentRuns.ToArrayAsync(), r => Assert.Null(r.PurgedAt));
            var round = await db.ReviewRounds.SingleAsync();
            round.Report("Cancelled", DateTime.UtcNow);
            round.Finish(0.1m, false, DateTime.UtcNow);
            await db.SaveChangesAsync();
            var target = new ReviewRetentionTarget(db);
            var context = new RetentionContext(
                DateTime.UtcNow.AddDays(31),
                new() { BatchPauseMilliseconds = 0 },
                false
            );
            Assert.Equal(2, await target.PurgeAsync(context, default));
        }
        using (var db = rig.NewDb())
        {
            var round = await db.ReviewRounds.SingleAsync();
            Assert.Equal(roundId, round.Id);
            Assert.Equal("[]", round.FeedbackJson);
            Assert.Null(round.Snapshot);
            Assert.Equal(hash, round.SnapshotHash);
            Assert.Equal(0.1m, round.CostUsd);
            var receipt = await db.ReviewReceipts.SingleAsync();
            Assert.Equal("comment:1", receipt.Key);
            Assert.Null(receipt.Reply);
            Assert.True(receipt.Delivered);
        }
        using (var db = rig.NewDb())
            await rig.NewCleaner(
                    new()
                    {
                        CompletedRequestDays = 1,
                        HardDeleteDays = 1,
                        BatchPauseMilliseconds = 0,
                    },
                    db: db
                )
                .RunOnceAsync(default);
        rig.AdvanceDays(2);
        using (var db = rig.NewDb())
            await rig.NewCleaner(
                    new()
                    {
                        CompletedRequestDays = 1,
                        HardDeleteDays = 1,
                        BatchPauseMilliseconds = 0,
                    },
                    db: db
                )
                .RunOnceAsync(default);
        using (var db = rig.NewDb())
        {
            Assert.Empty(await db.WorkRequests.ToArrayAsync());
            Assert.Empty(await db.ReviewRounds.ToArrayAsync());
            Assert.Empty(await db.ReviewReceipts.ToArrayAsync());
            Assert.Empty(await db.AgentRuns.ToArrayAsync());
        }
    }
}
