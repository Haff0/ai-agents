using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tasks;
using Hrm.Worker.Agents;
using Hrm.Worker.Consumers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Approvals;

public sealed class ApprovalPipelineTests
{
    [Fact]
    public async Task NewRunPausesBeforeExecutorAndKeepsExactPlanSnapshot()
    {
        var planner = new FakePlanner();
        var manager = new FakeManager();
        var approvals = new FakeApprovals();
        var pipeline = new PlannerManagerPipeline(
            planner,
            manager,
            NullLogger<PlannerManagerPipeline>.Instance,
            approvals,
            Options.Create(new ApprovalOptions())
        );
        var request = new WorkRequest(Guid.NewGuid(), "title", "description");
        request.MarkRunning();

        await Assert.ThrowsAsync<ApprovalPausedException>(() =>
            pipeline.ExecuteAsync(request, CancellationToken.None)
        );

        Assert.Equal(WorkRequestStatus.AwaitingApproval, request.Status);
        Assert.Equal("plan from planner", approvals.PendingPlan);
        Assert.Equal(0, manager.Calls);
    }

    [Fact]
    public async Task ApprovedRunSkipsPlannerAndExecutesOnlyApprovedText()
    {
        var planner = new FakePlanner();
        var manager = new FakeManager();
        var approvals = new FakeApprovals { ApprovedPlan = "approved original snapshot" };
        var pipeline = new PlannerManagerPipeline(
            planner,
            manager,
            NullLogger<PlannerManagerPipeline>.Instance,
            approvals,
            Options.Create(new ApprovalOptions())
        );
        var request = new WorkRequest(Guid.NewGuid(), "title", "description");
        request.MarkRunning();

        Assert.Equal("ok", await pipeline.ExecuteAsync(request, CancellationToken.None));
        Assert.Equal(0, planner.Calls);
        Assert.Equal("approved original snapshot", manager.LastPlan);
        Assert.Equal(1, manager.Calls);
    }

    [Fact]
    public async Task ApprovedDiffCompletesWithoutRerunningPlannerOrExecutor()
    {
        var planner = new FakePlanner();
        var manager = new FakeManager();
        var approvals = new FakeApprovals { ApprovedDiffSummary = "reviewed run is finished" };
        var pipeline = new PlannerManagerPipeline(
            planner,
            manager,
            NullLogger<PlannerManagerPipeline>.Instance,
            approvals,
            Options.Create(new ApprovalOptions())
        );
        var request = new WorkRequest(Guid.NewGuid(), "title", "description");
        request.MarkRunning();

        Assert.Equal(
            "reviewed run is finished",
            await pipeline.ExecuteAsync(request, CancellationToken.None)
        );
        Assert.Equal(0, planner.Calls);
        Assert.Equal(0, manager.Calls);
    }

    [Fact]
    public async Task ApprovedPayloadIsHandedToManagerCompletionWithoutExecutingPlannerOrImplementer()
    {
        var planner = new FakePlanner();
        var manager = new FakeManager();
        var approvals = new FakeApprovals
        {
            ApprovedDiff = new DiffApprovalPayload("base", "patch", "reviewed"),
        };
        var pipeline = new PlannerManagerPipeline(
            planner,
            manager,
            NullLogger<PlannerManagerPipeline>.Instance,
            approvals,
            Options.Create(new ApprovalOptions()),
            new ProjectPolicy()
        );
        var request = new WorkRequest(Guid.NewGuid(), "t", "d");
        request.MarkRunning();
        Assert.Equal("reviewed", await pipeline.ExecuteAsync(request, default));
        Assert.Equal(0, planner.Calls);
        Assert.Equal(0, manager.Calls);
        Assert.Equal(1, manager.ResumeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewSnapshotSkipsPlannerButStillRequiresConfiguredHumanApproval(
        bool approvalRequired
    )
    {
        var planner = new FakePlanner();
        var manager = new FakeManager();
        var approvals = new FakeApprovals();
        var pipeline = new PlannerManagerPipeline(
            planner,
            manager,
            NullLogger<PlannerManagerPipeline>.Instance,
            approvals,
            Options.Create(new ApprovalOptions { Enabled = approvalRequired })
        );
        var request = new WorkRequest(Guid.NewGuid(), "title", "description");
        request.AttachPreview(Guid.NewGuid(), "exact preview plan");
        request.MarkRunning();
        if (approvalRequired)
        {
            await Assert.ThrowsAsync<ApprovalPausedException>(() =>
                pipeline.ExecuteAsync(request, default)
            );
            Assert.Equal("exact preview plan", approvals.PendingPlan);
            Assert.Equal(0, manager.Calls);
        }
        else
        {
            Assert.Equal("ok", await pipeline.ExecuteAsync(request, default));
            Assert.Equal("exact preview plan", manager.LastPlan);
        }
        Assert.Equal(0, planner.Calls);
    }

    private sealed class ProjectPolicy : IProjectPolicyProvider
    {
        public Task<EffectiveProjectSettings> GetEffectiveAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(
                new ProjectSettingsService(Options.Create(new TenancyOptions())).Resolve(
                    new ProjectSettings
                    {
                        Review = new ReviewSettings { RequireHumanApproval = true },
                    }
                )
            );
    }

    [Fact]
    public async Task ProjectHumanRequirementPausesBeforePlannerOutputIsExecutedEvenWhenGlobalApprovalIsOff()
    {
        var planner = new FakePlanner();
        var manager = new FakeManager();
        var approvals = new FakeApprovals();
        var pipeline = new PlannerManagerPipeline(
            planner,
            manager,
            NullLogger<PlannerManagerPipeline>.Instance,
            approvals,
            Options.Create(new ApprovalOptions { Enabled = false }),
            new ProjectPolicy()
        );
        var request = new WorkRequest(Guid.NewGuid(), "t", "d");
        request.MarkRunning();
        await Assert.ThrowsAsync<ApprovalPausedException>(() =>
            pipeline.ExecuteAsync(request, default)
        );
        Assert.Equal(0, manager.Calls);
        Assert.Equal("plan from planner", approvals.PendingPlan);
    }

    [Fact]
    public async Task MissingMandatoryApprovalServiceFailsBeforePlannerOrManager()
    {
        var planner = new FakePlanner();
        var manager = new FakeManager();
        var pipeline = new PlannerManagerPipeline(
            planner,
            manager,
            NullLogger<PlannerManagerPipeline>.Instance,
            approvalOptions: Options.Create(new ApprovalOptions { Enabled = false }),
            projectPolicies: new ProjectPolicy()
        );
        var request = new WorkRequest(Guid.NewGuid(), "t", "d");
        request.MarkRunning();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.ExecuteAsync(request, default)
        );
        Assert.Equal(0, planner.Calls);
        Assert.Equal(0, manager.Calls);
    }

    private sealed class ScheduledPolicy : IProjectPolicyProvider
    {
        public Task<EffectiveProjectSettings> GetEffectiveAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(
                new ProjectSettingsService(Options.Create(new TenancyOptions())).Resolve(
                    new ProjectSettings
                    {
                        Git = new GitSettings { Provider = "github", OpenPullRequest = true },
                    }
                )
            );
    }

    private static WorkRequest ScheduledRequest()
    {
        var request = new WorkRequest(Guid.NewGuid(), "title", "description");
        var schedule = new Hrm.Domain.Schedules.Schedule(
            Guid.NewGuid(),
            request.TenantId,
            request.ProjectId,
            DateTime.UtcNow
        );
        schedule.Configure(
            "Maintenance",
            "* * * * *",
            "UTC",
            "Task",
            "https://github.com/example/repository",
            "main",
            true,
            2,
            10,
            DateTime.UtcNow.AddMinutes(1),
            DateTime.UtcNow
        );
        request.AttachSchedule(
            schedule,
            new Hrm.Domain.Schedules.ScheduleRun(
                schedule,
                "key",
                "cron",
                DateTime.UtcNow,
                DateTime.UtcNow
            )
        );
        request.MarkRunning();
        return request;
    }

    [Fact]
    public async Task ScheduledRequestRequiresApprovalWhenAllDefaultsAreOff()
    {
        var planner = new FakePlanner();
        var manager = new FakeManager();
        var approvals = new FakeApprovals();
        var pipeline = new PlannerManagerPipeline(
            planner,
            manager,
            NullLogger<PlannerManagerPipeline>.Instance,
            approvals,
            Options.Create(new ApprovalOptions { Enabled = false }),
            new ScheduledPolicy()
        );
        await Assert.ThrowsAsync<ApprovalPausedException>(() =>
            pipeline.ExecuteAsync(ScheduledRequest(), default)
        );
        Assert.Equal("plan from planner", approvals.PendingPlan);
        Assert.Equal(0, manager.Calls);
    }

    [Fact]
    public async Task ScheduledRequestCannotResumeSummaryWithoutExactRetainedDiff()
    {
        var planner = new FakePlanner();
        var manager = new FakeManager();
        var approvals = new FakeApprovals { ApprovedDiffSummary = "legacy summary" };
        var pipeline = new PlannerManagerPipeline(
            planner,
            manager,
            NullLogger<PlannerManagerPipeline>.Instance,
            approvals,
            Options.Create(new ApprovalOptions { Enabled = false }),
            new ScheduledPolicy()
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.ExecuteAsync(ScheduledRequest(), default)
        );
        Assert.Equal(0, planner.Calls);
        Assert.Equal(0, manager.Calls);
        Assert.Equal(0, manager.ResumeCalls);
    }

    private sealed class FakePlanner : IPlannerAgent
    {
        public int Calls { get; private set; }

        public Task<string> CreatePlanAsync(WorkRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult("plan from planner");
        }
    }

    private sealed class FakeManager : IManagerAgent
    {
        public int ResumeCalls;

        public Task<string> ResumeApprovedDiffAsync(
            WorkRequest request,
            DiffApprovalPayload diff,
            CancellationToken ct = default
        )
        {
            ResumeCalls++;
            return Task.FromResult(diff.Summary);
        }

        public int Calls { get; private set; }
        public string? LastPlan { get; private set; }

        public Task<string> ExecutePlanAsync(
            WorkRequest request,
            string? plan,
            CancellationToken ct = default
        )
        {
            Calls++;
            LastPlan = plan;
            return Task.FromResult("ok");
        }
    }

    private sealed class FakeApprovals : IApprovalService
    {
        public DiffApprovalPayload? ApprovedDiff { get; set; }

        public Task<DiffApprovalPayload?> GetApprovedDiffAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(ApprovedDiff);

        public string? ApprovedPlan { get; set; }
        public string? ApprovedDiffSummary { get; set; }
        public string? PendingPlan { get; private set; }

        public Task<string?> GetApprovedPlanAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(ApprovedPlan);

        public Task<string?> GetApprovedDiffSummaryAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(ApprovedDiffSummary);

        public Task RequestDiffAsync(
            WorkRequest request,
            DiffApprovalPayload diff,
            IReadOnlyList<string> reasons,
            CancellationToken ct
        ) => Task.CompletedTask;

        public Task RequestPlanAsync(WorkRequest request, string plan, CancellationToken ct)
        {
            PendingPlan = plan;
            request.AwaitApproval();
            return Task.CompletedTask;
        }

        public Task<ApprovalInfo?> GetLatestAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<ApprovalInfo?>(null);

        public Task<ApprovalOperationResult> DecideAsync(
            Guid id,
            string hash,
            bool approve,
            string actor,
            string? reason,
            string correlationId,
            CancellationToken ct
        ) => Task.FromResult(new ApprovalOperationResult(ApprovalOperationOutcome.NotFound));

        public Task<int> ExpireDueAsync(CancellationToken ct) => Task.FromResult(0);
    }
}
