using Hrm.Application.Abstractions.Candidates;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Hrm.Tests.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Candidates;

public sealed class CandidateBudgetHistoryTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(6)]
    public async Task Partial_group_admission_refunds_every_claim_before_any_invocation(int deny)
    {
        using var dir = new TempDir();
        var rig = new CandidateTestRig();
        rig.BudgetGuard.DenyAt = deny;
        await using var services = rig.Services(dir.Path);
        using var scope = services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider);
        var request = CandidateTestRig.Request();
        await Assert.ThrowsAsync<BudgetExceededException>(() =>
            scope
                .ServiceProvider.GetRequiredService<ICandidateGroupBudget>()
                .ReserveAsync(request, CandidateTestRig.Executions(request), default)
        );
        Assert.Equal(deny - 1, rig.BudgetGuard.Settled.Count);
        Assert.All(
            rig.BudgetGuard.Settled,
            r =>
            {
                Assert.Null(r.Outcome);
                Assert.True(r.Reservation.IsClosed);
            }
        );
        Assert.Empty(rig.Cli.Calls);
    }

    [Fact]
    public async Task Prepaid_slots_are_not_double_reserved_extra_models_are_guarded_and_ambient_lineage_does_not_leak()
    {
        using var dir = new TempDir();
        var rig = new CandidateTestRig();
        await using var services = rig.Services(dir.Path);
        using var scope = services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider);
        var request = CandidateTestRig.Request();
        var candidates = CandidateTestRig.Executions(request);
        var history = scope.ServiceProvider.GetRequiredService<ICandidateHistory>();
        var cost = scope.ServiceProvider.GetRequiredService<IDispatchCostRunner>();
        await using (
            var prepaid = await scope
                .ServiceProvider.GetRequiredService<ICandidateGroupBudget>()
                .ReserveAsync(request, candidates, default)
        )
        {
            await history.StartAsync(request, Guid.NewGuid(), candidates, default);
            using (prepaid.Enter(candidates[0].Id))
            {
                for (var i = 0; i < 2; i++)
                    await cost.RunAsync(
                        new(
                            "claude",
                            "claude-sonnet-5-5",
                            "task",
                            dir.Path,
                            TimeSpan.FromSeconds(5)
                        ),
                        new(request.WorkRequestId, "003", "P", ModelTier.T2),
                        default
                    );
                await cost.RunAsync(
                    new("claude", "claude-opus-5-5", "task", dir.Path, TimeSpan.FromSeconds(5)),
                    new(request.WorkRequestId, "003", "P", ModelTier.T3),
                    default
                );
            }
            await cost.RunAsync(
                new("claude", "claude-sonnet-5-5", "outside", dir.Path, TimeSpan.FromSeconds(5)),
                new(request.WorkRequestId, "003", "other", ModelTier.T2),
                default
            );
        }
        Assert.Equal(8, rig.BudgetGuard.Contexts.Count);
        Assert.Equal(4, rig.BudgetGuard.Settled.Count(r => r.Outcome is not null));
        Assert.Equal(4, rig.BudgetGuard.Settled.Count(r => r.Outcome is null));
        Assert.All(
            rig.BudgetGuard.Contexts.Where(c => c.ReservationMinutes is not null),
            c => Assert.Equal(125, c.ReservationMinutes)
        );
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var runs = await db.AgentRuns.AsNoTracking().ToListAsync();
        Assert.Equal(3, runs.Count(r => r.CandidateRunId == candidates[0].Id));
        Assert.Single(runs.Where(r => r.CandidateRunId is null));
        Assert.Equal(
            0.03m,
            await history.CostAsync(request.WorkRequestId, candidates[0].Id, default)
        );
        var result = CandidatePolicyScoreTests.Result(
            1,
            CandidatePolicyScoreTests.Green with
            {
                CostUsd = 0.03m,
            }
        ) with
        {
            Id = candidates[0].Id,
            Verdict = "Selected",
            Reason = "safe result sk-ABCDEFGHIJKLMNOPQRSTUV1234",
        };
        await history.CompleteAsync(request.WorkRequestId, result, default);
        var detail = await scope
            .ServiceProvider.GetRequiredService<GetWorkRequestHandler>()
            .HandleResultAsync(request.WorkRequestId, default);
        Assert.Equal(3, detail!.Candidates!.Count);
        var selected = Assert.Single(detail.Candidates.Where(c => c.Verdict == "Selected"));
        Assert.Equal(0.03m, selected.CostUsd);
        Assert.DoesNotContain("ABCDEFGHIJKLMNOPQRSTUV", selected.Reason);
        using var other = services.CreateScope();
        CandidateTestRig.Tenant(other.ServiceProvider, Guid.NewGuid());
        Assert.Null(
            await other
                .ServiceProvider.GetRequiredService<GetWorkRequestHandler>()
                .HandleResultAsync(request.WorkRequestId, default)
        );
        var otherDb = other.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await otherDb.CandidateRuns.ToListAsync());
        otherDb.CandidateRuns.Add(
            CandidateRun.Start(
                Guid.NewGuid(),
                DefaultIds.TenantId,
                request.WorkRequestId,
                Guid.NewGuid(),
                "P",
                1,
                "claude",
                "model"
            )
        );
        await Assert.ThrowsAsync<TenantIsolationException>(() => otherDb.SaveChangesAsync());
        Assert.Contains(
            "ALTER TABLE \"CandidateRuns\" FORCE ROW LEVEL SECURITY",
            RowLevelSecuritySql.EnableScript()
        );
        var tracked = await db.WorkRequests.SingleAsync(w => w.Id == request.WorkRequestId);
        tracked.RequestCancel();
        await db.SaveChangesAsync();
        Assert.True(await history.CancellationRequestedAsync(request.WorkRequestId, default));
    }

    [Fact]
    public async Task Failed_candidate_keeps_charged_cost_even_when_no_qualifying_score_exists()
    {
        using var dir = new TempDir();
        var rig = new CandidateTestRig();
        await using var services = rig.Services(dir.Path);
        using var scope = services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider);
        var request = CandidateTestRig.Request();
        var candidates = CandidateTestRig.Executions(request);
        await using var lease = await scope
            .ServiceProvider.GetRequiredService<ICandidateGroupBudget>()
            .ReserveAsync(request, candidates, default);
        var history = scope.ServiceProvider.GetRequiredService<ICandidateHistory>();
        await history.StartAsync(request, Guid.NewGuid(), candidates, default);
        await history.CompleteAsync(
            request.WorkRequestId,
            new(
                candidates[0].Id,
                1,
                new(
                    "P",
                    Hrm.Application.Abstractions.Dispatch.PackageOutcomeStatus.Failed,
                    "host failure",
                    null,
                    "T2",
                    1,
                    null
                ),
                null,
                "Failed",
                "host failure",
                0.2m
            ),
            default
        );
        var detail = await scope
            .ServiceProvider.GetRequiredService<GetWorkRequestHandler>()
            .HandleResultAsync(request.WorkRequestId, default);
        var failed = Assert.Single(detail!.Candidates!.Where(c => c.Verdict == "Failed"));
        Assert.Null(failed.Score);
        Assert.Equal(0.2m, failed.CostUsd);
    }

    [Fact]
    public async Task Unknown_cost_is_not_silently_ranked_as_free()
    {
        using var dir = new TempDir();
        var rig = new CandidateTestRig();
        await using var services = rig.Services(dir.Path);
        using var scope = services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = new WorkRequest(Guid.NewGuid(), "candidate", "cost");
        db.WorkRequests.Add(work);
        var candidate = Guid.NewGuid();
        var known = AgentRun.Start(work.Id, "claude", "model", "T2");
        known.RecordCandidate(candidate);
        known.RecordUsage(1, 1, 0.1m, "cli");
        known.Complete("{}");
        var unknown = AgentRun.Start(work.Id, "claude", "model", "T2");
        unknown.RecordCandidate(candidate);
        unknown.Complete("{}");
        db.AgentRuns.AddRange(known, unknown);
        await db.SaveChangesAsync();
        Assert.Null(
            await scope
                .ServiceProvider.GetRequiredService<ICandidateHistory>()
                .CostAsync(work.Id, candidate, default)
        );
    }
}
