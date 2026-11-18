using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Cost;

public sealed class RunTriggerSourceTests
{
    [Fact]
    public void NewRunWithoutProvenanceIsUnknownAndUsageCannotReplaceItsSource()
    {
        var run = AgentRun.Start(Guid.NewGuid(), "claude", "model", "T2");
        Assert.Equal(RunTriggerSources.Unknown, run.TriggerSource);
        run.RecordUsage(1, 2, 0.3m, "cli", null);
        Assert.Equal(RunTriggerSources.Unknown, run.TriggerSource);
        Assert.Equal(0.3m, run.CostUsd);
    }

    [Theory]
    [InlineData("api")]
    [InlineData("chat")]
    [InlineData("schedule")]
    [InlineData("plan_run")]
    [InlineData("issue_intake")]
    [InlineData("review_round")]
    [InlineData("repair")]
    [InlineData("candidate")]
    [InlineData("triage")]
    [InlineData("planner")]
    public void ClosedSourcesAreRecordedBeforeInvocation(string source)
    {
        var run = AgentRun.Start(Guid.NewGuid(), "claude", "model", "T2", triggerSource: source);
        Assert.Equal(source, run.TriggerSource);
    }

    [Theory]
    [InlineData("")]
    [InlineData("API")]
    [InlineData("haff:forged")]
    [InlineData("unsupported")]
    public void InvalidSourcesCannotBeRecorded(string source) =>
        Assert.Throws<ArgumentException>(() =>
            AgentRun.Start(Guid.NewGuid(), "claude", "model", "T2", triggerSource: source)
        );

    [Fact]
    public async Task LegacyNullRemainsReadableThroughEfMaterialization()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var db = new AppDbContext(options);
        var property = db
            .Model.FindEntityType(typeof(AgentRun))!
            .FindProperty(nameof(AgentRun.TriggerSource))!;
        Assert.True(property.IsNullable);
        Assert.Equal(RunTriggerSources.MaximumLength, property.GetMaxLength());

        // Mô phỏng row lịch sử: EF constructor không gọi factory dành cho run mới.
        var legacy = (AgentRun)Activator.CreateInstance(typeof(AgentRun), nonPublic: true)!;
        Assert.Null(legacy.TriggerSource);
        db.AgentRuns.Add(legacy);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Null((await db.AgentRuns.SingleAsync()).TriggerSource);
    }

    [Theory]
    [InlineData("triage")]
    [InlineData("planner")]
    [InlineData("repair")]
    public void ExplicitStageOverridesCandidateReviewAndOrigin(string stage)
    {
        var request = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        using var scope = RunTriggerSourceContext.Enter(
            request,
            tenant,
            RunTriggerSources.Schedule
        );
        Assert.Equal(
            stage,
            RunTriggerSourceContext.Resolve(request, tenant, stage, candidate: true)
        );
        Assert.Equal(stage, RunTriggerSourceContext.Resolve(request, tenant, stage, review: true));
        Assert.Equal(
            RunTriggerSources.Candidate,
            RunTriggerSourceContext.Resolve(request, tenant, candidate: true)
        );
        Assert.Equal(
            RunTriggerSources.ReviewRound,
            RunTriggerSourceContext.Resolve(request, tenant, review: true)
        );
        Assert.Equal(RunTriggerSources.Schedule, RunTriggerSourceContext.Resolve(request, tenant));
    }

    [Theory]
    [InlineData("api")]
    [InlineData("schedule")]
    [InlineData("candidate")]
    [InlineData("review_round")]
    [InlineData("invalid")]
    public void DirectStageFieldCannotMasqueradeAsAnOriginOrLineage(string value) =>
        Assert.Throws<ArgumentException>(() =>
            RunTriggerSourceContext.Resolve(Guid.NewGuid(), Guid.NewGuid(), value)
        );

    [Fact]
    public async Task ContextRestoresAfterAwaitedFailureAndDoesNotSupplyAnotherIdentity()
    {
        var request = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        using var outer = RunTriggerSourceContext.Enter(request, tenant, RunTriggerSources.Api);
        var previous = RunTriggerSourceContext.Current;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var inner = RunTriggerSourceContext.Enter(
                Guid.NewGuid(),
                Guid.NewGuid(),
                RunTriggerSources.Chat
            );
            await Task.Yield();
            Assert.Equal(
                RunTriggerSources.Unknown,
                RunTriggerSourceContext.Resolve(request, tenant)
            );
            throw new InvalidOperationException("expected failure");
        });
        Assert.Same(previous, RunTriggerSourceContext.Current);
        Assert.Equal(RunTriggerSources.Api, RunTriggerSourceContext.Resolve(request, tenant));
        Assert.Equal(
            RunTriggerSources.Unknown,
            RunTriggerSourceContext.Resolve(request, Guid.NewGuid())
        );
    }

    [Fact]
    public async Task ParallelRequestsKeepIndependentOrigins()
    {
        var previous = RunTriggerSourceContext.Current;
        await Task.WhenAll(
            new[]
            {
                RunTriggerSources.Api,
                RunTriggerSources.Chat,
                RunTriggerSources.Schedule,
            }.Select(async origin =>
            {
                var request = Guid.NewGuid();
                var tenant = Guid.NewGuid();
                using var scope = RunTriggerSourceContext.Enter(request, tenant, origin);
                await Task.Yield();
                Assert.Equal(origin, RunTriggerSourceContext.Resolve(request, tenant));
            })
        );
        Assert.Same(previous, RunTriggerSourceContext.Current);
    }
}
