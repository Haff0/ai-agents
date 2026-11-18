using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Preview;

public sealed class PlanPreview : ITenantScoped
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public string CreatedBy { get; private set; } = "";
    public string RequestHash { get; private set; } = "";
    public string? PayloadJson { get; private set; }
    public decimal EstimatedCostMin { get; private set; }
    public decimal EstimatedCostMax { get; private set; }
    public decimal? PlanningCostUsd { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime ExpiresUtc { get; private set; }

    private PlanPreview() { }

    public static PlanPreview Create(
        Guid tenant,
        Guid project,
        string actor,
        string hash,
        DateTime now,
        int ttlMinutes
    )
    {
        if (
            tenant == Guid.Empty
            || project == Guid.Empty
            || string.IsNullOrWhiteSpace(actor)
            || actor.Length > 200
            || hash.Length != 64
            || ttlMinutes is < 1 or > 30
        )
            throw new ArgumentException("Invalid preview identity or lifetime.");
        return new()
        {
            TenantId = tenant,
            ProjectId = project,
            CreatedBy = actor,
            RequestHash = hash,
            CreatedUtc = now,
            ExpiresUtc = now.AddMinutes(ttlMinutes),
        };
    }

    public void Complete(string payload, decimal min, decimal max, decimal? planningCost)
    {
        if (
            PayloadJson != null
            || string.IsNullOrWhiteSpace(payload)
            || payload.Length > 160000
            || min < 0
            || max < min
            || planningCost < 0
        )
            throw new ArgumentException("Invalid preview payload.");
        PayloadJson = payload;
        EstimatedCostMin = min;
        EstimatedCostMax = max;
        PlanningCostUsd = planningCost;
    }
}
