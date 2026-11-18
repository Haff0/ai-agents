using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Security;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Application.Features.Preview;

/// <summary>Read-only estimates: no admission, reservation, ledger or model calls.</summary>
public sealed class CostEstimator(
    ICostCalculator costs,
    IPreviewRouter router,
    IOutputRedactor? redactor = null
)
{
    public PreviewPackage Estimate(
        string id,
        string title,
        string description,
        IReadOnlyList<string> scope,
        IReadOnlyList<string> dependencies,
        ProjectRoutingPolicy? policy = null,
        RoutingDecision? selected = null,
        int candidates = 1
    )
    {
        var route = selected ?? router.Preview(new(title, description, scope, Policy: policy));
        var center =
            Math.Max(0, costs.EstimateRun(route.Cli, route.Model, route.Tier))
            * Math.Clamp(candidates, 1, 3);
        return new(
            id,
            (redactor ?? new DefaultOutputRedactor()).Redact(UntrustedData.Sanitize(title)),
            dependencies,
            scope,
            new(route.Tier.ToString(), route.Cli, route.Model, route.TimeoutMinutes, route.Reasons),
            Math.Round(center * 0.6m, 6),
            Math.Round(center * 1.4m, 6),
            (int)Math.Max(1, Math.Ceiling(route.TimeoutMinutes * 0.2)),
            Math.Max(1, route.TimeoutMinutes)
        );
    }
}
