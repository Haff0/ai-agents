using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Application.Features.Dispatch;

/// <summary>Dry-run của một plan: ước tính từng package và cảnh báo mà không tạo checkout hay chạy AI nào.</summary>
internal sealed class DispatchPreviewer(
    Hrm.Application.Features.Preview.CostEstimator? estimator,
    Hrm.Application.Abstractions.Preview.IPreviewRouter? previewRouter,
    Hrm.Application.Abstractions.Preview.IPreviewBudgetReader? previewBudget,
    Hrm.Application.Abstractions.Tenancy.ITenantContext? previewTenant,
    Hrm.Application.Abstractions.Candidates.CandidatePolicy candidatePolicy
)
{
    private const string UnavailableMessage = "Preview estimator is unavailable.";
    private const string NoRoutingMessage = "No policy-approved routing is available for dry-run.";

    public async Task<DispatchResult> PreviewAsync(
        DispatchRequest request,
        PlanLoadResult load,
        CancellationToken ct
    )
    {
        if (estimator == null || previewRouter == null)
            return PlanDispatcher.InvalidField(UnavailableMessage);

        List<PreviewPackage> estimates;
        try
        {
            estimates = Estimate(request, load.Graph);
        }
        catch (Exception ex) when (ex is RoutingPolicyException or NoAvailableCliException)
        {
            return PlanDispatcher.InvalidField(NoRoutingMessage);
        }

        var expectedRuns = ExpectedRuns(load.Graph, estimates);
        var executionMax = ExecutionMax(load.Graph, estimates);
        var warnings = StaticWarnings(request, load.Graph, expectedRuns);
        if (previewBudget != null)
            warnings.AddRange(await BudgetWarningsAsync(executionMax, expectedRuns, ct));
        return new DispatchResult(
            DispatchStatus.Previewed,
            load.Issues,
            load.Graph,
            null,
            PreviewPackages: estimates,
            PreviewWarnings: warnings
        );
    }

    private List<PreviewPackage> Estimate(DispatchRequest request, PackageGraph graph)
    {
        var estimates = new List<PreviewPackage>();
        foreach (var package in graph.Packages)
            estimates.Add(EstimatePackage(package, request.Policy));
        return estimates;
    }

    private PreviewPackage EstimatePackage(WorkPackage package, ProjectRoutingPolicy? basePolicy)
    {
        var policy = PolicyFor(package, basePolicy);
        var route = previewRouter!.Preview(
            new(package.Title, package.Body, package.FilesScope, Policy: policy),
            PreviewFloor(package)
        );
        return estimator!.Estimate(
            package.Id,
            package.Title,
            package.Body,
            package.FilesScope,
            package.DependsOn,
            policy,
            route,
            CandidateCount(package)
        );
    }

    private static ProjectRoutingPolicy? PolicyFor(
        WorkPackage package,
        ProjectRoutingPolicy? basePolicy
    )
    {
        if (package.Cli is not { } cli)
            return basePolicy;
        if (
            basePolicy?.AllowedClis != null
            && !basePolicy.AllowedClis.Contains(cli, StringComparer.OrdinalIgnoreCase)
        )
            throw new RoutingPolicyException("Package CLI is not allowed by project policy.");
        return new ProjectRoutingPolicy(
            new[] { cli },
            basePolicy?.AllowedModels,
            basePolicy?.MaxTier
        );
    }

    private static ModelTier PreviewFloor(WorkPackage package)
    {
        var floor = PackageRoles.MinTier(package.Role);
        if (Enum.TryParse<ModelTier>(package.Tier, out var declared) && Enum.IsDefined(declared))
            floor = (ModelTier)Math.Max((int)floor, (int)declared);
        return floor;
    }

    private int CandidateCount(WorkPackage package) =>
        Math.Clamp(
            Math.Max(
                package.Candidates,
                candidatePolicy.Enabled && candidatePolicy.AutoOnComplexity
                    ? candidatePolicy.MaxCandidates
                    : 1
            ),
            1,
            candidatePolicy.MaxCandidates
        );

    private int ExpectedRuns(PackageGraph graph, List<PreviewPackage> estimates) =>
        estimates.Sum(p =>
            (PackageRoles.RequiresReview(graph.Find(p.Id)!.Role) ? 2 : 1)
            * CandidateCount(graph.Find(p.Id)!)
        );

    private static decimal ExecutionMax(PackageGraph graph, List<PreviewPackage> estimates) =>
        estimates.Sum(p =>
            p.EstimatedCostMax * (PackageRoles.RequiresReview(graph.Find(p.Id)!.Role) ? 2 : 1)
        );

    private List<string> StaticWarnings(
        DispatchRequest request,
        PackageGraph graph,
        int expectedRuns
    )
    {
        var warnings = new List<string>
        {
            "Routing uses configured policy without model triage or CLI probing. Rows estimate initial implementation only; retries, repair and provider planning are excluded.",
        };
        if (
            graph.Packages.Any(p => p.Candidates > 1)
            || candidatePolicy.Enabled
                && (candidatePolicy.AutoOnComplexity || candidatePolicy.AfterRepairFailure)
        )
            warnings.Add(
                "Candidate rows multiply initial implementation estimates; budget checks add review at the preview route. Alternative targets, repair/provider retries and host validation may add cost/time. Host group admission is authoritative."
            );
        if (!candidatePolicy.Enabled && graph.Packages.Any(p => p.Candidates > 1))
            warnings.Add(
                "Best-of-N is disabled by host policy; candidate execution will be blocked."
            );
        if (request.MaxRuns is > 0 && request.MaxRuns < expectedRuns)
            warnings.Add(
                "Expected implementation/review runs exceed the requested dispatch run limit."
            );
        return warnings;
    }

    private async Task<IEnumerable<string>> BudgetWarningsAsync(
        decimal executionMax,
        int expectedRuns,
        CancellationToken ct
    )
    {
        try
        {
            return await previewBudget!.WarningsAsync(
                Hrm.Domain.Tenancy.DefaultIds.ProjectIdFor(
                    previewTenant?.TenantId ?? Hrm.Domain.Tenancy.DefaultIds.TenantId
                ),
                executionMax,
                expectedRuns,
                ct
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return ["Current budget state could not be read; execution will recheck admission."];
        }
    }
}
