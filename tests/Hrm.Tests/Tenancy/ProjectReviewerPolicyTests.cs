using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Features.Cost;
using Hrm.Application.Features.Dispatch;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Tenancy;

public sealed class ProjectReviewerPolicyTests
{
    [Fact]
    public async Task SeparateReviewerInvocationUsesProjectBudgetNetworkPolicyAndTierCap()
    {
        using var tmp = new TempDir();
        var path = tmp.Sub("review");
        Directory.CreateDirectory(Path.Combine(path, ".ai-run"));
        var runner = new CostRunner();
        var router = new Router();
        var reviewer = new CliPackageReviewer(
            router,
            new ForbiddenRunner(),
            Options.Create(new DispatchOptions { ReviewerTierBump = 1 }),
            NullLogger<CliPackageReviewer>.Instance,
            runner
        );
        var workId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var policy = new ProjectRoutingPolicy(new[] { "fake" }, new[] { "model" }, ModelTier.T2);
        var decision = new RoutingDecision(
            ModelTier.T2,
            RoutingSource.Rule,
            "model",
            "fake",
            Array.Empty<string>(),
            null,
            5,
            policy
        );
        var result = new RunResult(
            "1.0",
            "pkg",
            "completed",
            "summary",
            Array.Empty<RunFileChange>(),
            Array.Empty<RunVerification>(),
            Array.Empty<RunAcceptance>(),
            new("fake", "model", "T2"),
            Array.Empty<string>(),
            Array.Empty<string>(),
            new(1, 2, 3)
        );
        var package = new WorkPackage(
            "pkg",
            "plan",
            "title",
            "implementer",
            "T2",
            "fake",
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            "ai/plan/pkg",
            5,
            "body"
        );
        var review = await reviewer.ReviewAsync(
            new(
                package,
                new(path, package.Branch, new string('a', 40), path),
                result,
                decision,
                new string('a', 40),
                1,
                workId,
                projectId,
                false
            ),
            default
        );
        Assert.Equal(ReviewDecisionKind.Accept, review.Decision);
        Assert.Same(policy, router.Seen!.Policy);
        Assert.Equal(ModelTier.T2, runner.Context!.Tier);
        Assert.Equal(workId, runner.Context.WorkRequestId);
        Assert.Equal(projectId, runner.Context.ProjectId);
        Assert.Equal("pkg:review", runner.Context.PackageId);
        Assert.False(runner.Request!.Sandbox()!.AllowNetwork);
    }

    private sealed class Router : IModelRouter
    {
        public RoutingDecision? Seen;

        public Task<RoutingDecision> RouteAsync(RoutingInput input, CancellationToken ct) =>
            throw new NotImplementedException();

        public RoutingDecision? Escalate(RoutingDecision current)
        {
            Seen = current;
            return null;
        }
    }

    private sealed class ForbiddenRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            throw new InvalidOperationException("Budget accounting must not be bypassed.");
    }

    private sealed class CostRunner : IDispatchCostRunner
    {
        public AiCliRequest? Request;
        public DispatchCostContext? Context;

        public async Task<AiCliResult> RunAsync(
            AiCliRequest request,
            DispatchCostContext context,
            CancellationToken ct
        )
        {
            Request = request;
            Context = context;
            await File.WriteAllTextAsync(
                Path.Combine(request.WorkDir, ".ai-run/review.json"),
                """{"package_id":"pkg","decision":"accept","findings":[]}""",
                ct
            );
            return new(0, "", "", false, TimeSpan.Zero, false);
        }

        public Task<CostReport?> CompleteAsync(
            Guid workRequestId,
            bool completed,
            CancellationToken ct
        ) => throw new NotImplementedException();
    }
}
