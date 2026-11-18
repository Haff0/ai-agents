using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Features.Dispatch;

/// <summary>Chọn tier/CLI/model cho một package: router quyết định, tier Director ghi và role là sàn.</summary>
internal sealed class PackageRouter(
    IModelRouter router,
    ICliAvailability? availability,
    bool includeCostContext
)
{
    public async Task<RoutingDecision> RouteAsync(
        PackageExecutionRequest request,
        CancellationToken ct
    )
    {
        var package = request.Package;
        var input = new RoutingInput(
            package.Title,
            package.Body,
            package.FilesScope,
            Policy: request.Policy,
            CostContext: includeCostContext
                ? new RoutingCostContext(
                    request.WorkRequestId,
                    Hrm.Domain.Tenancy.DefaultIds.TenantId,
                    Hrm.Domain.Tenancy.DefaultIds.ProjectId,
                    package.PlanId
                )
                : null
        );
        var decision = await router.RouteAsync(input, ct).ConfigureAwait(false);
        decision = RaiseToFloor(decision, Floor(package));
        return CanPinCli(request, package, decision) ? PinCli(decision, package.Cli!) : decision;
    }

    public static ModelTier Floor(WorkPackage package)
    {
        var floor = PackageRoles.MinTier(package.Role);
        if (
            package.Tier is not null
            && Enum.TryParse<ModelTier>(package.Tier, out var declared)
            && declared > floor
        )
            floor = declared;
        return floor;
    }

    // Tier Director đã ghi và tier tối thiểu của role là SÀN: router chỉ được nâng thêm, không hạ.
    private RoutingDecision RaiseToFloor(RoutingDecision decision, ModelTier floor)
    {
        while (decision.Tier < floor)
        {
            var next = router.Escalate(decision);
            if (next is null)
                break;
            decision = next;
        }
        return decision;
    }

    // CLI ghim trong package: dùng khi khả dụng và project không giới hạn model (model rỗng = mặc định của provider).
    private bool CanPinCli(
        PackageExecutionRequest request,
        WorkPackage package,
        RoutingDecision decision
    ) =>
        !string.IsNullOrWhiteSpace(package.Cli)
        && !string.Equals(package.Cli, decision.Cli, StringComparison.OrdinalIgnoreCase)
        && request.Policy?.AllowedModels is null
        && (
            request.Policy?.AllowedClis is null
            || request.Policy.AllowedClis.Contains(package.Cli, StringComparer.OrdinalIgnoreCase)
        )
        && (availability is null || availability.IsAvailable(package.Cli));

    private static RoutingDecision PinCli(RoutingDecision decision, string cli)
    {
        var reasons = new List<string>(decision.Reasons) { $"package pins cli '{cli}'" };
        return decision with { Cli = cli, Model = string.Empty, Reasons = reasons };
    }
}
